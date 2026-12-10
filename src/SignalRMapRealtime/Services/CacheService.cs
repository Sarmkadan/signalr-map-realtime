#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Services;

using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SignalRMapRealtime.Configuration;

/// <summary>
/// Caching service that provides a unified interface for caching operations.
/// Supports both local memory caching and distributed caching (Redis).
/// Abstracts caching complexity from business logic.
/// </summary>
public interface ICacheService
{
    /// <summary>
    /// Retrieves a cached value if it exists, otherwise executes the factory function and caches the result.
    /// </summary>
    Task<T> GetOrCreateAsync<T>(string key, Func<Task<T>> factory, TimeSpan? expiration = null);

    /// <summary>
    /// Retrieves a cached value if it exists.
    /// </summary>
    Task<T?> GetAsync<T>(string key);

    /// <summary>
    /// Stores a value in the cache with optional expiration.
    /// </summary>
    Task SetAsync<T>(string key, T value, TimeSpan? expiration = null);

    /// <summary>
    /// Removes a specific cached value.
    /// </summary>
    Task RemoveAsync(string key);

    /// <summary>
    /// Removes all cached values that match a pattern.
    /// </summary>
    Task RemoveByPatternAsync(string pattern);

    /// <summary>
    /// Clears all cached values.
    /// </summary>
    Task ClearAsync();

    /// <summary>
    /// Checks if a key exists in the cache.
    /// </summary>
    Task<bool> ExistsAsync(string key);
}

/// <summary>
/// In-memory implementation of the cache service using .NET's IMemoryCache.
/// Suitable for single-instance deployments.
/// </summary>
public class MemoryCacheService : ICacheService
{
    private readonly IMemoryCache _memoryCache;
    private readonly ILogger<MemoryCacheService> _logger;
    private readonly CachingOptions _options;
    private readonly ConcurrentDictionary<string, byte> _trackedKeys = new();
    // Guards _trackedKeys together with the matching cache entries so the two never disagree.
    private readonly object _trackingLock = new();

    public MemoryCacheService(
        IMemoryCache memoryCache,
        ILogger<MemoryCacheService> logger,
        IOptions<CachingOptions> options)
    {
        _memoryCache = memoryCache;
        _logger = logger;
        _options = options.Value;
    }

    /// <summary>
    /// Retrieves or creates a cached value. Uses GetOrCreate internally for efficiency.
    /// </summary>
    public async Task<T> GetOrCreateAsync<T>(string key, Func<Task<T>> factory, TimeSpan? expiration = null)
    {
        if (!_options.Enabled)
            return await factory().ConfigureAwait(false);

        if (_memoryCache.TryGetValue(key, out T? cachedValue))
        {
            _logger.LogDebug("Cache hit for key: {Key}", key);
            return cachedValue!;
        }

        _logger.LogDebug("Cache miss for key: {Key}. Creating value...", key);

        var value = await factory().ConfigureAwait(false);
        SetEntry(key, value, expiration);
        return value;
    }

    /// <summary>
    /// Retrieves a cached value if it exists.
    /// </summary>
    public Task<T?> GetAsync<T>(string key)
    {
        if (!_options.Enabled)
            return Task.FromResult<T?>(default);

        var found = _memoryCache.TryGetValue(key, out T? value);
        if (found)
            _logger.LogDebug("Cache hit for key: {Key}", key);
        else
            _logger.LogDebug("Cache miss for key: {Key}", key);

        return Task.FromResult(value);
    }

    /// <summary>
    /// Stores a value in the cache with optional expiration.
    /// </summary>
    public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null)
    {
        if (!_options.Enabled)
            return Task.CompletedTask;

        SetEntry(key, value, expiration);
        _logger.LogDebug("Cached value for key: {Key} with expiration: {Expiration}", key, expiration);

        return Task.CompletedTask;
    }

    private void SetEntry<T>(string key, T value, TimeSpan? expiration)
    {
        var cacheOptions = new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = expiration ?? TimeSpan.FromSeconds(_options.DefaultDurationSeconds),
            SlidingExpiration = TimeSpan.FromSeconds(_options.DefaultDurationSeconds / 2)
        };
        cacheOptions.RegisterPostEvictionCallback(OnEntryEvicted);

        lock (_trackingLock)
        {
            _trackedKeys[key] = 0;
            _memoryCache.Set(key, value, cacheOptions);
        }
    }

    // Callbacks run asynchronously, so by the time this runs the key may already hold a newer entry.
    private void OnEntryEvicted(object key, object? value, EvictionReason reason, object? state)
    {
        if (key is not string cacheKey)
            return;

        lock (_trackingLock)
        {
            if (!_memoryCache.TryGetValue(cacheKey, out _))
                _trackedKeys.TryRemove(cacheKey, out _);
        }
    }

    /// <summary>
    /// Removes a specific cached value.
    /// </summary>
    public Task RemoveAsync(string key)
    {
        _memoryCache.Remove(key);
        _logger.LogDebug("Removed cache for key: {Key}", key);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Removes cached values whose keys match a glob pattern (e.g., "locations:*"). '*' matches any run of
    /// characters, including none; all other characters match literally, case-sensitively.
    /// Only entries written through this service are considered.
    /// </summary>
    public Task RemoveByPatternAsync(string pattern)
    {
        int removed;
        lock (_trackingLock)
        {
            removed = RemoveTrackedKeys(key => MatchesPattern(pattern, key));
        }

        _logger.LogDebug("Removed {Count} cache entries for pattern: {Pattern}", removed, pattern);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Clears all cached values written through this service. Entries set directly on the underlying
    /// IMemoryCache are not affected.
    /// </summary>
    public Task ClearAsync()
    {
        _logger.LogWarning("Clearing all cache entries");
        lock (_trackingLock)
        {
            RemoveTrackedKeys(_ => true);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Snapshot of the keys currently tracked for invalidation. Used by unit tests.
    /// </summary>
    internal IReadOnlyCollection<string> TrackedKeys => _trackedKeys.Keys.ToArray();

    // Caller must hold _trackingLock.
    private int RemoveTrackedKeys(Func<string, bool> predicate)
    {
        var matched = _trackedKeys.Keys.Where(predicate).ToList();
        foreach (var key in matched)
        {
            _memoryCache.Remove(key);
            _trackedKeys.TryRemove(key, out _);
        }

        return matched.Count;
    }

    // Iterative wildcard match with '*' as the only metacharacter. Avoids regex, so no backtracking blow-up.
    internal static bool MatchesPattern(string pattern, string key)
    {
        int p = 0, k = 0, starPattern = -1, starKey = 0;
        while (k < key.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                starPattern = p++;
                starKey = k;
            }
            else if (p < pattern.Length && pattern[p] == key[k])
            {
                p++;
                k++;
            }
            else if (starPattern >= 0)
            {
                p = starPattern + 1;
                k = ++starKey;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;

        return p == pattern.Length;
    }

    /// <summary>
    /// Checks if a key exists in the cache.
    /// </summary>
    public Task<bool> ExistsAsync(string key)
    {
        var exists = _memoryCache.TryGetValue(key, out _);
        return Task.FromResult(exists);
    }
}
