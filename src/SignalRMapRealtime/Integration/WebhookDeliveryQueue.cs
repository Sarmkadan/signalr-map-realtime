#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Integration;

using System.Text.Json;
using System.Threading.Channels;

/// <summary>
/// Accepts outbound webhook deliveries from event handlers without waiting for subscriber endpoints.
/// </summary>
public interface IWebhookDeliveryQueue
{
    /// <summary>
    /// Queues a delivery of the payload to the subscription. Returns once the delivery is queued,
    /// or dead-lettered if the queue is full, so a slow subscriber never blocks the publisher.
    /// </summary>
    /// <param name="subscription">The subscription to deliver to.</param>
    /// <param name="payload">The event payload to deliver.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="subscription"/> or <paramref name="payload"/> is null.</exception>
    Task EnqueueAsync(WebhookSubscription subscription, OutboundWebhookPayload payload);
}

/// <summary>
/// Bounded in-process queue for outbound webhook deliveries, drained by a background worker.
/// Deliveries run concurrently up to a fixed limit, so a subscriber that is slow or down only occupies
/// its own slots and cannot stall the event pipeline that produced the event.
/// </summary>
public sealed class WebhookDeliveryQueue : BackgroundService, IWebhookDeliveryQueue
{
    /// <summary>
    /// Maximum number of deliveries waiting in the queue.
    /// </summary>
    public const int QueueCapacity = 10_000;

    /// <summary>
    /// Maximum number of deliveries in flight at the same time.
    /// </summary>
    public const int MaxConcurrentDeliveries = 16;

    private readonly ILogger<WebhookDeliveryQueue> _logger;
    private readonly IWebhookDispatcher _dispatcher;
    private readonly IDeadLetterRepository _deadLetterRepository;
    private readonly Channel<PendingDelivery> _channel = Channel.CreateBounded<PendingDelivery>(
        new BoundedChannelOptions(QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true
        });

    /// <summary>
    /// Initializes a new instance of the <see cref="WebhookDeliveryQueue"/> class.
    /// </summary>
    /// <param name="logger">Logger for queue and delivery diagnostics.</param>
    /// <param name="dispatcher">Dispatcher that performs the HTTP delivery.</param>
    /// <param name="deadLetterRepository">Repository receiving deliveries that could not be queued.</param>
    /// <exception cref="ArgumentNullException">Thrown when any parameter is null.</exception>
    public WebhookDeliveryQueue(
        ILogger<WebhookDeliveryQueue> logger,
        IWebhookDispatcher dispatcher,
        IDeadLetterRepository deadLetterRepository)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(deadLetterRepository);

        _logger = logger;
        _dispatcher = dispatcher;
        _deadLetterRepository = deadLetterRepository;
    }

    /// <summary>
    /// Queues a delivery without waiting for it to run. If the queue is full, the delivery is written to the
    /// dead-letter repository instead of being dropped silently.
    /// </summary>
    /// <param name="subscription">The subscription to deliver to.</param>
    /// <param name="payload">The event payload to deliver.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="subscription"/> or <paramref name="payload"/> is null.</exception>
    public async Task EnqueueAsync(WebhookSubscription subscription, OutboundWebhookPayload payload)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(payload);

        if (_channel.Writer.TryWrite(new PendingDelivery(subscription, payload)))
        {
            return;
        }

        _logger.LogError(
            "Webhook delivery queue is full; dead-lettering event {EventId} for subscription {SubscriptionId}",
            payload.EventId,
            subscription.Id);

        await _deadLetterRepository.AddAsync(new WebhookDeadLetter
        {
            SubscriptionId = subscription.Id,
            SubscriptionName = subscription.Name,
            TargetUrl = subscription.Url,
            EventType = payload.EventType,
            EventId = payload.EventId,
            Payload = JsonSerializer.Serialize(payload, WebhookDispatcher.PayloadSerializerOptions),
            ErrorMessage = "Webhook delivery queue is full",
            RetryCount = 0,
            FirstAttemptedAt = DateTime.UtcNow
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads queued deliveries and starts each one as soon as a concurrency slot is free.
    /// </summary>
    /// <param name="stoppingToken">Token signalled when the host shuts down.</param>
    /// <returns>A task that completes when the host stops.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Webhook delivery queue started");

        using var slots = new SemaphoreSlim(MaxConcurrentDeliveries, MaxConcurrentDeliveries);

        await foreach (var pending in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            await slots.WaitAsync(stoppingToken).ConfigureAwait(false);
            _ = DeliverAsync(pending, slots);
        }
    }

    /// <summary>
    /// Performs one queued delivery and releases its concurrency slot. Exceptions are logged, never propagated.
    /// </summary>
    /// <param name="pending">The delivery to perform.</param>
    /// <param name="slots">Semaphore limiting concurrent deliveries.</param>
    /// <returns>A task representing the delivery.</returns>
    private async Task DeliverAsync(PendingDelivery pending, SemaphoreSlim slots)
    {
        try
        {
            await _dispatcher.DispatchAsync(pending.Subscription, pending.Payload).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Unexpected error delivering webhook event {EventId} to subscription {SubscriptionId}",
                pending.Payload.EventId,
                pending.Subscription.Id);
        }
        finally
        {
            slots.Release();
        }
    }

    /// <summary>
    /// A queued delivery awaiting a concurrency slot.
    /// </summary>
    /// <param name="Subscription">The subscription to deliver to.</param>
    /// <param name="Payload">The event payload to deliver.</param>
    private sealed record PendingDelivery(WebhookSubscription Subscription, OutboundWebhookPayload Payload);
}
