#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Integration;

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

/// <summary>
/// In-memory implementation of the dead-letter repository for failed webhook deliveries.
/// For production, consider replacing with a persistent store (database, blob storage, etc.).
/// </summary>
public class InMemoryDeadLetterRepository : IDeadLetterRepository
{
    private readonly ILogger<InMemoryDeadLetterRepository> _logger;
    private readonly ConcurrentDictionary<Guid, WebhookDeadLetter> _deadLetters = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryDeadLetterRepository"/> class.
    /// </summary>
    /// <param name="logger">Logger for tracking repository operations.</param>
    public InMemoryDeadLetterRepository(ILogger<InMemoryDeadLetterRepository> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Adds a dead letter entry for a permanently failed webhook delivery.
    /// </summary>
    /// <param name="deadLetter">The dead letter entry to add.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public Task AddAsync(WebhookDeadLetter deadLetter)
    {
        ArgumentNullException.ThrowIfNull(deadLetter);

        _deadLetters[deadLetter.Id] = deadLetter;

        _logger.LogInformation(
            "Added dead letter entry {DeadLetterId} for subscription {SubscriptionId} (event {EventId})",
            deadLetter.Id,
            deadLetter.SubscriptionId,
            deadLetter.EventId);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Gets a dead letter entry by ID.
    /// </summary>
    /// <param name="id">The dead letter ID.</param>
    /// <returns>The dead letter entry, or null if not found.</returns>
    public Task<WebhookDeadLetter?> GetAsync(Guid id)
    {
        _deadLetters.TryGetValue(id, out var deadLetter);
        return Task.FromResult(deadLetter);
    }

    /// <summary>
    /// Gets all dead letter entries.
    /// </summary>
    /// <returns>All dead letter entries.</returns>
    public Task<IEnumerable<WebhookDeadLetter>> GetAllAsync()
    {
        return Task.FromResult(_deadLetters.Values.AsEnumerable());
    }

    /// <summary>
    /// Gets dead letter entries for a specific subscription.
    /// </summary>
    /// <param name="subscriptionId">The subscription ID.</param>
    /// <returns>Dead letter entries for the subscription.</returns>
    public Task<IEnumerable<WebhookDeadLetter>> GetBySubscriptionAsync(Guid subscriptionId)
    {
        var results = _deadLetters.Values.Where(d => d.SubscriptionId == subscriptionId);
        return Task.FromResult(results);
    }

    /// <summary>
    /// Marks a dead letter entry as resolved.
    /// </summary>
    /// <param name="id">The dead letter ID.</param>
    /// <param name="resolutionNotes">Notes about the resolution.</param>
    /// <returns>True if the entry was found and updated, false otherwise.</returns>
    public Task<bool> MarkResolvedAsync(Guid id, string? resolutionNotes = null)
    {
        if (_deadLetters.TryGetValue(id, out var deadLetter))
        {
            deadLetter.IsResolved = true;
            deadLetter.ResolutionNotes = resolutionNotes;
            _logger.LogInformation("Dead letter {DeadLetterId} marked as resolved", id);
            return Task.FromResult(true);
        }

        return Task.FromResult(false);
    }

    /// <summary>
    /// Removes a dead letter entry.
    /// </summary>
    /// <param name="id">The dead letter ID.</param>
    /// <returns>True if the entry was found and removed, false otherwise.</returns>
    public Task<bool> RemoveAsync(Guid id)
    {
        var removed = _deadLetters.TryRemove(id, out _);
        if (removed)
        {
            _logger.LogInformation("Dead letter {DeadLetterId} removed", id);
        }
        return Task.FromResult(removed);
    }

    /// <summary>
    /// Gets the count of unresolved dead letters.
    /// </summary>
    /// <returns>Number of unresolved dead letters.</returns>
    public Task<int> GetUnresolvedCountAsync()
    {
        var count = _deadLetters.Values.Count(d => !d.IsResolved);
        return Task.FromResult(count);
    }
}