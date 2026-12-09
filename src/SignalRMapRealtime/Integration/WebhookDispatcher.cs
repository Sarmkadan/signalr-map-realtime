#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Integration;

using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;

/// <summary>
/// Delivers outbound webhook events to subscriber endpoints.
/// Each endpoint gets its own Polly pipeline: exponential-backoff retries for transient failures
/// (network errors, per-attempt timeouts, HTTP 408/429/5xx) wrapped around a circuit breaker, so one
/// dead or slow subscriber fails fast without affecting other endpoints. Deliveries that exhaust their
/// retries or are rejected by an open circuit are recorded in the dead-letter repository.
/// </summary>
public class WebhookDispatcher : IWebhookDispatcher
{
    /// <summary>
    /// Name of the HttpClient registered for outbound webhook delivery.
    /// </summary>
    public const string HttpClientName = "WebhookDispatcher";

    // Breaker statistics window. Within it, MinimumThroughput consecutive-looking failures open the circuit.
    private static readonly TimeSpan CircuitSamplingDuration = TimeSpan.FromSeconds(60);

    // Polly requires at least two calls in the breaker's sampling window before it can open.
    private const int MinimumCircuitThroughput = 2;

    // Response bodies kept in error messages and dead letters are truncated to this length.
    private const int MaxErrorBodyLength = 512;

    /// <summary>
    /// JSON options used for every outbound payload, shared with the delivery queue so both serialize identically.
    /// </summary>
    internal static readonly JsonSerializerOptions PayloadSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private readonly ILogger<WebhookDispatcher> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IDeadLetterRepository _deadLetterRepository;
    private readonly ConcurrentDictionary<EndpointPolicyKey, ResiliencePipeline<DeliveryAttempt>> _pipelines = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="WebhookDispatcher"/> class.
    /// </summary>
    /// <param name="logger">Logger for delivery diagnostics.</param>
    /// <param name="httpClientFactory">Factory providing the configured webhook HttpClient.</param>
    /// <param name="deadLetterRepository">Repository receiving permanently failed deliveries.</param>
    /// <exception cref="ArgumentNullException">Thrown when any parameter is null.</exception>
    public WebhookDispatcher(
        ILogger<WebhookDispatcher> logger,
        IHttpClientFactory httpClientFactory,
        IDeadLetterRepository deadLetterRepository)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(deadLetterRepository);

        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _deadLetterRepository = deadLetterRepository;
    }

    /// <summary>
    /// Delivers the payload to the subscription endpoint, retrying transient failures with exponential backoff
    /// and short-circuiting while the endpoint's circuit is open. A final failure is written to the dead-letter repository.
    /// </summary>
    /// <param name="subscription">The webhook subscription to deliver to.</param>
    /// <param name="payload">The event payload to deliver.</param>
    /// <returns>A task containing the delivery result, including the number of retries performed.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="subscription"/> or <paramref name="payload"/> is null.</exception>
    public async Task<WebhookDeliveryResult> DispatchAsync(WebhookSubscription subscription, OutboundWebhookPayload payload)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(payload);

        var body = JsonSerializer.Serialize(payload, PayloadSerializerOptions);
        var pipeline = GetOrCreatePipeline(subscription);
        var attemptedAt = DateTime.UtcNow;
        var attempts = 0;
        string? lastAttemptError = null;
        var result = new WebhookDeliveryResult { AttemptedAt = attemptedAt };

        try
        {
            // CancellationToken.None: the pipeline is not caller-cancelled; each attempt has its own timeout.
            var attempt = await pipeline.ExecuteAsync(async ct =>
            {
                attempts++;
                try
                {
                    var outcome = await SendAttemptAsync(subscription, body, ct).ConfigureAwait(false);
                    if (!outcome.IsSuccess)
                    {
                        lastAttemptError = DescribeHttpFailure(outcome);
                    }

                    return outcome;
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                {
                    lastAttemptError = DescribeFailure(ex);
                    throw;
                }
            }, CancellationToken.None).ConfigureAwait(false);

            result.Success = attempt.IsSuccess;
            result.StatusCode = (int)attempt.StatusCode;
            result.ErrorMessage = attempt.IsSuccess ? null : DescribeHttpFailure(attempt);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or BrokenCircuitException)
        {
            // An open circuit says nothing about the cause, so report the last real attempt error alongside it.
            result.Success = false;
            result.ErrorMessage = lastAttemptError is null || ex is not BrokenCircuitException
                ? DescribeFailure(ex)
                : $"{DescribeFailure(ex)}; last attempt: {lastAttemptError}";
        }

        result.RetryCount = Math.Max(0, attempts - 1);
        result.Duration = DateTime.UtcNow - attemptedAt;

        // Subscription counters are shared by concurrent deliveries to the same subscription.
        lock (subscription)
        {
            if (result.Success)
            {
                subscription.LastSuccessAt = DateTime.UtcNow;
                subscription.TotalSuccesses++;
                subscription.ConsecutiveFailures = 0;
            }
            else
            {
                subscription.LastFailureAt = DateTime.UtcNow;
                subscription.TotalFailures++;
                subscription.ConsecutiveFailures++;
            }
        }

        if (result.Success)
        {
            _logger.LogInformation(
                "Webhook event {EventId} delivered to {Url} after {RetryCount} retry(s)",
                payload.EventId,
                subscription.Url,
                result.RetryCount);
            return result;
        }

        _logger.LogWarning(
            "Webhook event {EventId} failed for {Url} after {RetryCount} retry(s): {ErrorMessage}",
            payload.EventId,
            subscription.Url,
            result.RetryCount,
            result.ErrorMessage);

        await _deadLetterRepository.AddAsync(new WebhookDeadLetter
        {
            SubscriptionId = subscription.Id,
            SubscriptionName = subscription.Name,
            TargetUrl = subscription.Url,
            EventType = payload.EventType,
            EventId = payload.EventId,
            Payload = body,
            ErrorMessage = result.ErrorMessage ?? "Unknown error",
            RetryCount = result.RetryCount,
            FirstAttemptedAt = attemptedAt
        }).ConfigureAwait(false);

        return result;
    }

    /// <summary>
    /// Returns the cached resilience pipeline for the subscription's endpoint, creating it on first use.
    /// The key includes the retry and breaker settings, so a changed subscription gets a pipeline built from its current settings.
    /// </summary>
    /// <param name="subscription">The subscription whose endpoint pipeline is needed.</param>
    /// <returns>The resilience pipeline dedicated to the subscription's endpoint.</returns>
    private ResiliencePipeline<DeliveryAttempt> GetOrCreatePipeline(WebhookSubscription subscription)
    {
        var key = new EndpointPolicyKey(
            subscription.Url,
            subscription.MaxRetries,
            subscription.BaseDelaySeconds,
            subscription.MaxDelaySeconds,
            subscription.CircuitBreakerThreshold,
            subscription.CircuitBreakerDurationSeconds);

        return _pipelines.GetOrAdd(key, BuildPipeline);
    }

    /// <summary>
    /// Builds the retry-over-circuit-breaker pipeline for one endpoint. Retries sit outside the breaker,
    /// so every attempt is counted by the breaker, and an open circuit is not retried.
    /// </summary>
    /// <param name="key">The endpoint and its policy settings.</param>
    /// <returns>The resilience pipeline for the endpoint.</returns>
    private ResiliencePipeline<DeliveryAttempt> BuildPipeline(EndpointPolicyKey key)
    {
        var url = key.Url;

        return new ResiliencePipelineBuilder<DeliveryAttempt>()
            .AddRetry(new RetryStrategyOptions<DeliveryAttempt>
            {
                MaxRetryAttempts = key.MaxRetries,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromSeconds(key.BaseDelaySeconds),
                // MaxDelay must not be below Delay, or Polly rejects the configuration.
                MaxDelay = TimeSpan.FromSeconds(Math.Max(key.BaseDelaySeconds, key.MaxDelaySeconds)),
                UseJitter = true,
                ShouldHandle = args => ValueTask.FromResult(IsTransientOutcome(args.Outcome)),
                OnRetry = args =>
                {
                    _logger.LogWarning(
                        "Webhook retry {AttemptNumber} for {Url} in {Delay}s: {Error}",
                        args.AttemptNumber,
                        url,
                        args.RetryDelay.TotalSeconds,
                        DescribeOutcome(args.Outcome));
                    return ValueTask.CompletedTask;
                }
            })
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<DeliveryAttempt>
            {
                // Opens when every call in the sampling window failed and at least the threshold number of calls were made.
                FailureRatio = 1.0,
                MinimumThroughput = Math.Max(MinimumCircuitThroughput, key.CircuitBreakerThreshold),
                SamplingDuration = CircuitSamplingDuration,
                BreakDuration = TimeSpan.FromSeconds(key.CircuitBreakerDurationSeconds),
                ShouldHandle = args => ValueTask.FromResult(IsTransientOutcome(args.Outcome)),
                OnOpened = args =>
                {
                    _logger.LogWarning(
                        "Webhook circuit opened for {Url} for {Duration}s",
                        url,
                        args.BreakDuration.TotalSeconds);
                    return ValueTask.CompletedTask;
                },
                OnClosed = _ =>
                {
                    _logger.LogInformation("Webhook circuit closed for {Url}", url);
                    return ValueTask.CompletedTask;
                }
            })
            .Build();
    }

    /// <summary>
    /// Sends a single delivery attempt with a fresh request, applying the per-subscription timeout.
    /// The response body is read only for failures, and the response is disposed before returning.
    /// </summary>
    /// <param name="subscription">The subscription being delivered to.</param>
    /// <param name="body">The serialized payload.</param>
    /// <param name="cancellationToken">Pipeline cancellation token.</param>
    /// <returns>The HTTP status and, for failures, a truncated response body.</returns>
    /// <exception cref="HttpRequestException">Thrown on transport-level failures.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the attempt exceeds the subscription timeout.</exception>
    private async Task<DeliveryAttempt> SendAttemptAsync(
        WebhookSubscription subscription,
        string body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, subscription.Url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(subscription.Secret))
        {
            request.Headers.TryAddWithoutValidation(
                "X-Webhook-Signature",
                $"sha256={ComputeHmacSha256(body, subscription.Secret)}");
        }

        foreach (var header in subscription.Headers)
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attemptCts.CancelAfter(TimeSpan.FromSeconds(subscription.TimeoutSeconds));

        var client = _httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, attemptCts.Token).ConfigureAwait(false);

        var responseBody = response.IsSuccessStatusCode
            ? string.Empty
            : Truncate(await response.Content.ReadAsStringAsync(attemptCts.Token).ConfigureAwait(false));

        return new DeliveryAttempt(response.StatusCode, responseBody);
    }

    /// <summary>
    /// Decides whether an attempt failure is transient and therefore retried and counted by the circuit breaker.
    /// Transport errors, per-attempt timeouts, HTTP 408, 429 and 5xx are transient; other 4xx responses are permanent.
    /// </summary>
    /// <param name="outcome">The outcome of the attempt.</param>
    /// <returns>True if the outcome is transient.</returns>
    private static bool IsTransientOutcome(Outcome<DeliveryAttempt> outcome) => outcome.Exception switch
    {
        HttpRequestException or OperationCanceledException => true,
        null => outcome.Result is { } attempt && IsTransientStatus(attempt.StatusCode),
        _ => false
    };

    /// <summary>
    /// Checks whether an HTTP status code signals a transient server-side or rate-limit condition.
    /// </summary>
    /// <param name="statusCode">The HTTP status code.</param>
    /// <returns>True for 408, 429 and 5xx.</returns>
    private static bool IsTransientStatus(HttpStatusCode statusCode) =>
        (int)statusCode is 408 or 429 or >= 500;

    /// <summary>
    /// Builds a short human-readable description of a retry or breaker outcome for logging.
    /// </summary>
    /// <param name="outcome">The outcome to describe.</param>
    /// <returns>The description.</returns>
    private static string DescribeOutcome(Outcome<DeliveryAttempt> outcome) => outcome.Exception switch
    {
        { } exception => DescribeFailure(exception),
        null when outcome.Result is { } attempt => DescribeHttpFailure(attempt),
        _ => "Unknown outcome"
    };

    /// <summary>
    /// Describes an exception that ended a delivery.
    /// </summary>
    /// <param name="exception">The exception.</param>
    /// <returns>The description.</returns>
    private static string DescribeFailure(Exception exception) => exception switch
    {
        BrokenCircuitException => "circuit breaker is open for this endpoint",
        OperationCanceledException => "delivery attempt timed out",
        _ => exception.Message
    };

    /// <summary>
    /// Describes a failed HTTP response, including the truncated response body when present.
    /// </summary>
    /// <param name="attempt">The failed attempt.</param>
    /// <returns>The description.</returns>
    private static string DescribeHttpFailure(DeliveryAttempt attempt) =>
        string.IsNullOrEmpty(attempt.Body)
            ? $"HTTP {(int)attempt.StatusCode}"
            : $"HTTP {(int)attempt.StatusCode}: {attempt.Body}";

    /// <summary>
    /// Truncates a response body to <see cref="MaxErrorBodyLength"/> characters.
    /// </summary>
    /// <param name="value">The body text.</param>
    /// <returns>The truncated text.</returns>
    private static string Truncate(string value) =>
        value.Length <= MaxErrorBodyLength ? value : value[..MaxErrorBodyLength];

    /// <summary>
    /// Computes the HMAC-SHA256 signature of the payload as lowercase hex.
    /// </summary>
    /// <param name="payload">The serialized payload.</param>
    /// <param name="secret">The shared secret.</param>
    /// <returns>The hex-encoded signature.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="payload"/> or <paramref name="secret"/> is null.</exception>
    private static string ComputeHmacSha256(string payload, string secret)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(secret);

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hashBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    /// <summary>
    /// Result of one HTTP delivery attempt that completed without a transport exception.
    /// </summary>
    /// <param name="StatusCode">The HTTP status returned by the endpoint.</param>
    /// <param name="Body">The truncated response body; empty for successful responses.</param>
    private sealed record DeliveryAttempt(HttpStatusCode StatusCode, string Body)
    {
        /// <summary>
        /// Gets a value indicating whether the status code is 2xx.
        /// </summary>
        public bool IsSuccess => (int)StatusCode is >= 200 and < 300;
    }

    /// <summary>
    /// Identifies a pipeline: one endpoint plus the policy settings it was built with.
    /// </summary>
    /// <param name="Url">The subscription endpoint URL.</param>
    /// <param name="MaxRetries">Maximum retries per delivery.</param>
    /// <param name="BaseDelaySeconds">Base delay for exponential backoff.</param>
    /// <param name="MaxDelaySeconds">Upper bound for a single backoff delay.</param>
    /// <param name="CircuitBreakerThreshold">Minimum calls in the sampling window before the breaker can open.</param>
    /// <param name="CircuitBreakerDurationSeconds">How long the breaker stays open.</param>
    private readonly record struct EndpointPolicyKey(
        string Url,
        int MaxRetries,
        int BaseDelaySeconds,
        int MaxDelaySeconds,
        int CircuitBreakerThreshold,
        int CircuitBreakerDurationSeconds);
}

/// <summary>
/// Interface for the webhook dispatcher service.
/// </summary>
public interface IWebhookDispatcher
{
    /// <summary>
    /// Delivers a webhook event to the subscription endpoint with retry, circuit-breaker and dead-letter handling.
    /// </summary>
    /// <param name="subscription">The webhook subscription to deliver to.</param>
    /// <param name="payload">The event payload to deliver.</param>
    /// <returns>A task containing the delivery result.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="subscription"/> or <paramref name="payload"/> is null.</exception>
    Task<WebhookDeliveryResult> DispatchAsync(WebhookSubscription subscription, OutboundWebhookPayload payload);
}

/// <summary>
/// Interface for the dead-letter repository of permanently failed webhook deliveries.
/// </summary>
public interface IDeadLetterRepository
{
    /// <summary>
    /// Adds a dead-letter entry for a permanently failed webhook delivery.
    /// </summary>
    /// <param name="deadLetter">The dead-letter entry to add.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="deadLetter"/> is null.</exception>
    Task AddAsync(WebhookDeadLetter deadLetter);
}
