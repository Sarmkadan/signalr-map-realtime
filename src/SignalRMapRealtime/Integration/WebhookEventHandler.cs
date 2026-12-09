#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Integration;

using Microsoft.Extensions.Logging;
using SignalRMapRealtime.Events;

/// <summary>
/// Handles domain events and dispatches them to configured webhook subscriptions.
/// This enables outbound webhook delivery for events like VehicleStaleEvent, VehicleActiveEvent, etc.
/// </summary>
public class WebhookEventHandler :
    IEventHandler<VehicleStaleEvent>,
    IEventHandler<VehicleActiveEvent>,
    IEventHandler<GeofenceDwellEvent>
{
    private readonly ILogger<WebhookEventHandler> _logger;
    private readonly IWebhookDeliveryQueue _deliveryQueue;
    private readonly IWebhookSubscriptionRepository _subscriptionRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebhookEventHandler"/> class.
    /// </summary>
    /// <param name="logger">Logger for tracking handler operations.</param>
    /// <param name="deliveryQueue">Queue that performs outbound delivery in the background.</param>
    /// <param name="subscriptionRepository">Repository for webhook subscriptions.</param>
    /// <exception cref="ArgumentNullException">Thrown when any parameter is null.</exception>
    public WebhookEventHandler(
        ILogger<WebhookEventHandler> logger,
        IWebhookDeliveryQueue deliveryQueue,
        IWebhookSubscriptionRepository subscriptionRepository)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(deliveryQueue);
        ArgumentNullException.ThrowIfNull(subscriptionRepository);

        _logger = logger;
        _deliveryQueue = deliveryQueue;
        _subscriptionRepository = subscriptionRepository;
    }

    /// <summary>
    /// Handles the VehicleStaleEvent by dispatching to matching webhook subscriptions.
    /// </summary>
    /// <param name="event">The vehicle stale event to handle.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task HandleAsync(VehicleStaleEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        _logger.LogInformation(
            "Dispatching VehicleStaleEvent for vehicle {VehicleId} to webhook subscriptions",
            @event.VehicleId);

        await DispatchToSubscriptionsAsync("VehicleStaleEvent", @event).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles the VehicleActiveEvent by dispatching to matching webhook subscriptions.
    /// </summary>
    /// <param name="event">The vehicle active event to handle.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task HandleAsync(VehicleActiveEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        _logger.LogInformation(
            "Dispatching VehicleActiveEvent for vehicle {VehicleId} to webhook subscriptions",
            @event.VehicleId);

        await DispatchToSubscriptionsAsync("VehicleActiveEvent", @event).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles the GeofenceDwellEvent by dispatching to matching webhook subscriptions.
    /// </summary>
    /// <param name="event">The geofence dwell event to handle.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task HandleAsync(GeofenceDwellEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        _logger.LogInformation(
            "Dispatching GeofenceDwellEvent for geofence {GeofenceId} to webhook subscriptions",
            @event.GeofenceId);

        await DispatchToSubscriptionsAsync("GeofenceDwellEvent", @event).ConfigureAwait(false);
    }

    /// <summary>
    /// Dispatches the event to all matching active webhook subscriptions.
    /// </summary>
    private async Task DispatchToSubscriptionsAsync(string eventType, DomainEvent domainEvent)
    {
        var subscriptions = await _subscriptionRepository.GetActiveSubscriptionsForEventAsync(eventType).ConfigureAwait(false);

        if (!subscriptions.Any())
        {
            _logger.LogDebug("No active webhook subscriptions for event type {EventType}", eventType);
            return;
        }

        _logger.LogInformation(
            "Found {Count} active subscription(s) for event type {EventType}",
            subscriptions.Count(),
            eventType);

        var payload = new OutboundWebhookPayload
        {
            EventId = domainEvent.EventId,
            EventType = eventType,
            EventName = domainEvent.EventName,
            Timestamp = domainEvent.OccurredAt,
            Data = domainEvent,
            Source = "SignalRMapRealtime",
            Version = "1.0"
        };

        // Enqueue one delivery per subscription. Delivery happens in the background, so a slow or
        // unreachable subscriber cannot delay the publisher of the event.
        foreach (var subscription in subscriptions)
        {
            try
            {
                await _deliveryQueue.EnqueueAsync(subscription, payload).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to enqueue webhook for subscription {SubscriptionId} ({SubscriptionName})",
                    subscription.Id,
                    subscription.Name);
            }
        }
    }
}

/// <summary>
/// Interface for webhook subscription repository.
/// </summary>
public interface IWebhookSubscriptionRepository
{
    /// <summary>
    /// Gets all active subscriptions that should receive the specified event type.
    /// </summary>
    /// <param name="eventType">The event type to filter by.</param>
    /// <returns>Active subscriptions matching the event type.</returns>
    Task<IEnumerable<WebhookSubscription>> GetActiveSubscriptionsForEventAsync(string eventType);

    /// <summary>
    /// Gets a subscription by ID.
    /// </summary>
    /// <param name="id">The subscription ID.</param>
    /// <returns>The subscription, or null if not found.</returns>
    Task<WebhookSubscription?> GetAsync(Guid id);

    /// <summary>
    /// Gets all subscriptions.
    /// </summary>
    /// <returns>All subscriptions.</returns>
    Task<IEnumerable<WebhookSubscription>> GetAllAsync();

    /// <summary>
    /// Adds a new subscription.
    /// </summary>
    /// <param name="subscription">The subscription to add.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task AddAsync(WebhookSubscription subscription);

    /// <summary>
    /// Updates an existing subscription.
    /// </summary>
    /// <param name="subscription">The subscription to update.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task UpdateAsync(WebhookSubscription subscription);

    /// <summary>
    /// Removes a subscription.
    /// </summary>
    /// <param name="id">The subscription ID.</param>
    /// <returns>True if the subscription was found and removed, false otherwise.</returns>
    Task<bool> RemoveAsync(Guid id);
}