#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Integration;

using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

/// <summary>
/// Represents a webhook subscription for outbound event delivery.
/// Configures the target endpoint, event types to subscribe to, and delivery options.
/// </summary>
public class WebhookSubscription
{
    /// <summary>
    /// Unique identifier for the subscription.
    /// </summary>
    [JsonPropertyName("id")]
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Human-readable name for the subscription.
    /// </summary>
    [Required]
    [MaxLength(100)]
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The target URL to deliver webhook events to.
    /// </summary>
    [Required]
    [Url]
    [MaxLength(500)]
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// Secret key used to sign webhook payloads (HMAC-SHA256).
    /// If null or empty, no signature will be added.
    /// </summary>
    [MaxLength(256)]
    [JsonPropertyName("secret")]
    public string? Secret { get; set; }

    /// <summary>
    /// Event types this subscription should receive.
    /// Empty list means all events.
    /// </summary>
    [JsonPropertyName("eventTypes")]
    public List<string> EventTypes { get; set; } = new();

    /// <summary>
    /// Whether this subscription is active.
    /// </summary>
    [JsonPropertyName("isActive")]
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Maximum number of retry attempts for failed deliveries.
    /// </summary>
    [Range(0, 10)]
    [JsonPropertyName("maxRetries")]
    public int MaxRetries { get; set; } = 3;

    /// <summary>
    /// Base delay in seconds for exponential backoff.
    /// </summary>
    [Range(1, 60)]
    [JsonPropertyName("baseDelaySeconds")]
    public int BaseDelaySeconds { get; set; } = 2;

    /// <summary>
    /// Maximum delay in seconds between retries.
    /// </summary>
    [Range(1, 300)]
    [JsonPropertyName("maxDelaySeconds")]
    public int MaxDelaySeconds { get; set; } = 60;

    /// <summary>
    /// Timeout in seconds for the HTTP request.
    /// </summary>
    [Range(1, 120)]
    [JsonPropertyName("timeoutSeconds")]
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Custom headers to include in the webhook request.
    /// </summary>
    [JsonPropertyName("headers")]
    public Dictionary<string, string> Headers { get; set; } = new();

    /// <summary>
    /// Circuit breaker threshold - number of consecutive failures before opening.
    /// </summary>
    [Range(1, 100)]
    [JsonPropertyName("circuitBreakerThreshold")]
    public int CircuitBreakerThreshold { get; set; } = 5;

    /// <summary>
    /// Duration in seconds the circuit breaker stays open before half-open.
    /// </summary>
    [Range(1, 300)]
    [JsonPropertyName("circuitBreakerDurationSeconds")]
    public int CircuitBreakerDurationSeconds { get; set; } = 30;

    /// <summary>
    /// When the subscription was created.
    /// </summary>
    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When the subscription was last updated.
    /// </summary>
    [JsonPropertyName("updatedAt")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Last successful delivery timestamp.
    /// </summary>
    [JsonPropertyName("lastSuccessAt")]
    public DateTime? LastSuccessAt { get; set; }

    /// <summary>
    /// Last failed delivery timestamp.
    /// </summary>
    [JsonPropertyName("lastFailureAt")]
    public DateTime? LastFailureAt { get; set; }

    /// <summary>
    /// Number of consecutive failures.
    /// </summary>
    [JsonPropertyName("consecutiveFailures")]
    public int ConsecutiveFailures { get; set; }

    /// <summary>
    /// Total number of successful deliveries.
    /// </summary>
    [JsonPropertyName("totalSuccesses")]
    public long TotalSuccesses { get; set; }

    /// <summary>
    /// Total number of failed deliveries.
    /// </summary>
    [JsonPropertyName("totalFailures")]
    public long TotalFailures { get; set; }
}

/// <summary>
/// Payload structure for outbound webhook delivery.
/// </summary>
public class OutboundWebhookPayload
{
    /// <summary>
    /// Unique event identifier.
    /// </summary>
    [JsonPropertyName("eventId")]
    public Guid EventId { get; set; }

    /// <summary>
    /// Event type name (e.g., "VehicleStaleEvent", "VehicleActiveEvent").
    /// </summary>
    [JsonPropertyName("eventType")]
    public string EventType { get; set; } = string.Empty;

    /// <summary>
    /// Event name for display purposes.
    /// </summary>
    [JsonPropertyName("eventName")]
    public string EventName { get; set; } = string.Empty;

    /// <summary>
    /// Timestamp when the event occurred.
    /// </summary>
    [JsonPropertyName("timestamp")]
    public DateTime Timestamp { get; set; }

    /// <summary>
    /// The event data payload.
    /// </summary>
    [JsonPropertyName("data")]
    public object? Data { get; set; }

    /// <summary>
    /// Source of the event (e.g., "SignalRMapRealtime").
    /// </summary>
    [JsonPropertyName("source")]
    public string Source { get; set; } = "SignalRMapRealtime";

    /// <summary>
    /// Version of the webhook payload format.
    /// </summary>
    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0";
}

/// <summary>
/// Result of a webhook delivery attempt.
/// </summary>
public class WebhookDeliveryResult
{
    /// <summary>
    /// Whether the delivery was successful.
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// HTTP status code from the target endpoint.
    /// </summary>
    public int? StatusCode { get; set; }

    /// <summary>
    /// Error message if delivery failed.
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Number of retry attempts made.
    /// </summary>
    public int RetryCount { get; set; }

    /// <summary>
    /// Time taken for the delivery attempt.
    /// </summary>
    public TimeSpan Duration { get; set; }

    /// <summary>
    /// Timestamp of the delivery attempt.
    /// </summary>
    public DateTime AttemptedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Dead letter entry for permanently failed webhook deliveries.
/// </summary>
public class WebhookDeadLetter
{
    /// <summary>
    /// Unique identifier for the dead letter entry.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// The subscription that failed.
    /// </summary>
    public Guid SubscriptionId { get; set; }

    /// <summary>
    /// The subscription name.
    /// </summary>
    public string SubscriptionName { get; set; } = string.Empty;

    /// <summary>
    /// The target URL that failed.
    /// </summary>
    public string TargetUrl { get; set; } = string.Empty;

    /// <summary>
    /// The event type that failed to deliver.
    /// </summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>
    /// The event ID that failed to deliver.
    /// </summary>
    public Guid EventId { get; set; }

    /// <summary>
    /// The payload that failed to deliver.
    /// </summary>
    public string Payload { get; set; } = string.Empty;

    /// <summary>
    /// The last error message.
    /// </summary>
    public string ErrorMessage { get; set; } = string.Empty;

    /// <summary>
    /// Number of retry attempts made.
    /// </summary>
    public int RetryCount { get; set; }

    /// <summary>
    /// When the delivery was first attempted.
    /// </summary>
    public DateTime FirstAttemptedAt { get; set; }

    /// <summary>
    /// When the delivery was moved to dead letter.
    /// </summary>
    public DateTime MovedToDeadLetterAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Whether this dead letter has been resolved.
    /// </summary>
    public bool IsResolved { get; set; }

    /// <summary>
    /// Resolution notes.
    /// </summary>
    public string? ResolutionNotes { get; set; }
}