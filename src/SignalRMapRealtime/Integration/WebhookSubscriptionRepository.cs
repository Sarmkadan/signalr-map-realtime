#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Integration;

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

/// <summary>
/// In-memory implementation of the webhook subscription repository.
/// For production, consider replacing with a persistent store (database, etc.).
/// </summary>
public class InMemoryWebhookSubscriptionRepository : IWebhookSubscriptionRepository
{
    private readonly ILogger<InMemoryWebhookSubscriptionRepository> _logger;
    private readonly ConcurrentDictionary<Guid, WebhookSubscription> _subscriptions = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryWebhookSubscriptionRepository"/> class.
    /// </summary>
    /// <param name="logger">Logger for tracking repository operations.</param>
    public InMemoryWebhookSubscriptionRepository(ILogger<InMemoryWebhookSubscriptionRepository> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Gets all active subscriptions that should receive the specified event type.
    /// </summary>
    /// <param name="eventType">The event type to filter by.</param>
    /// <returns>Active subscriptions matching the event type.</returns>
    public Task<IEnumerable<WebhookSubscription>> GetActiveSubscriptionsForEventAsync(string eventType)
    {
        ArgumentException.ThrowIfNullOrEmpty(eventType);

        var subscriptions = _subscriptions.Values
            .Where(s => s.IsActive)
            .Where(s => s.EventTypes.Count == 0 || s.EventTypes.Contains(eventType, StringComparer.OrdinalIgnoreCase))
            .ToList();

        return Task.FromResult(subscriptions.AsEnumerable());
    }

    /// <summary>
    /// Gets a subscription by ID.
    /// </summary>
    /// <param name="id">The subscription ID.</param>
    /// <returns>The subscription, or null if not found.</returns>
    public Task<WebhookSubscription?> GetAsync(Guid id)
    {
        _subscriptions.TryGetValue(id, out var subscription);
        return Task.FromResult(subscription);
    }

    /// <summary>
    /// Gets all subscriptions.
    /// </summary>
    /// <returns>All subscriptions.</returns>
    public Task<IEnumerable<WebhookSubscription>> GetAllAsync()
    {
        return Task.FromResult(_subscriptions.Values.AsEnumerable());
    }

    /// <summary>
    /// Adds a new subscription.
    /// </summary>
    /// <param name="subscription">The subscription to add.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public Task AddAsync(WebhookSubscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        if (_subscriptions.TryAdd(subscription.Id, subscription))
        {
            _logger.LogInformation("Added webhook subscription {SubscriptionId} ({SubscriptionName})", subscription.Id, subscription.Name);
        }
        else
        {
            _logger.LogWarning("Failed to add webhook subscription {SubscriptionId} - already exists", subscription.Id);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Updates an existing subscription.
    /// </summary>
    /// <param name="subscription">The subscription to update.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public Task UpdateAsync(WebhookSubscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        subscription.UpdatedAt = DateTime.UtcNow;

        if (_subscriptions.TryUpdate(subscription.Id, subscription, _subscriptions[subscription.Id]))
        {
            _logger.LogInformation("Updated webhook subscription {SubscriptionId} ({SubscriptionName})", subscription.Id, subscription.Name);
        }
        else
        {
            _logger.LogWarning("Failed to update webhook subscription {SubscriptionId} - not found", subscription.Id);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Removes a subscription.
    /// </summary>
    /// <param name="id">The subscription ID.</param>
    /// <returns>True if the subscription was found and removed, false otherwise.</returns>
    public Task<bool> RemoveAsync(Guid id)
    {
        var removed = _subscriptions.TryRemove(id, out var subscription);
        if (removed)
        {
            _logger.LogInformation("Removed webhook subscription {SubscriptionId} ({SubscriptionName})", id, subscription?.Name);
        }
        else
        {
            _logger.LogWarning("Failed to remove webhook subscription {SubscriptionId} - not found", id);
        }
        return Task.FromResult(removed);
    }
}