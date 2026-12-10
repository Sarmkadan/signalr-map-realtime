#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Tests.Services;

using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SignalRMapRealtime.Configuration;
using SignalRMapRealtime.Services;
using Xunit;

/// <summary>
/// Tests for key tracking, pattern invalidation and clearing in <see cref="MemoryCacheService"/>.
/// </summary>
public class MemoryCacheServiceTests
{
    private static MemoryCacheService CreateService(IMemoryCache cache) =>
        new(cache, NullLogger<MemoryCacheService>.Instance, Options.Create(new CachingOptions()));

    [Fact]
    public async Task RemoveByPatternAsync_RemovesOnlyMatchingKeys()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(cache);
        await service.SetAsync("locations:1", "a");
        await service.SetAsync("locations:2", "b");
        await service.SetAsync("vehicles:1", "c");

        await service.RemoveByPatternAsync("locations:*");

        (await service.ExistsAsync("locations:1")).Should().BeFalse();
        (await service.ExistsAsync("locations:2")).Should().BeFalse();
        (await service.ExistsAsync("vehicles:1")).Should().BeTrue();
        service.TrackedKeys.Should().BeEquivalentTo(new[] { "vehicles:1" });
    }

    [Fact]
    public async Task ClearAsync_RemovesAllTrackedEntries()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(cache);
        await service.SetAsync("locations:1", "a");
        await service.SetAsync("vehicles:1", "b");
        await service.GetOrCreateAsync("routes:1", () => Task.FromResult("c"));

        await service.ClearAsync();

        (await service.ExistsAsync("locations:1")).Should().BeFalse();
        (await service.ExistsAsync("vehicles:1")).Should().BeFalse();
        (await service.ExistsAsync("routes:1")).Should().BeFalse();
        service.TrackedKeys.Should().BeEmpty();
    }

    [Fact]
    public async Task GetOrCreateAsync_TracksCreatedKey()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(cache);

        await service.GetOrCreateAsync("vehicles:9", () => Task.FromResult(42));

        service.TrackedKeys.Should().Contain("vehicles:9");
    }

    [Fact]
    public async Task RemoveByPatternAsync_RemovesGetOrCreateEntries()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(cache);
        await service.GetOrCreateAsync("locations:7", () => Task.FromResult("x"));

        await service.RemoveByPatternAsync("locations:*");

        (await service.ExistsAsync("locations:7")).Should().BeFalse();
        service.TrackedKeys.Should().BeEmpty();
    }

    [Fact]
    public async Task EvictedEntry_IsRemovedFromTrackedKeys()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(cache);
        await service.SetAsync("locations:1", "a");
        await service.SetAsync("vehicles:1", "b");

        // Evicting straight from the underlying cache bypasses the service, so only the callback can untrack it.
        cache.Remove("locations:1");

        await WaitUntilAsync(() => !service.TrackedKeys.Contains("locations:1"));
        service.TrackedKeys.Should().BeEquivalentTo(new[] { "vehicles:1" });
    }

    [Fact]
    public async Task OverwrittenEntry_StaysTrackedAfterReplacementCallback()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(cache);
        await service.SetAsync("locations:1", "old");
        await service.SetAsync("locations:1", "new");

        // The callback for the replaced entry runs asynchronously; give it time to fire.
        await Task.Delay(200);

        service.TrackedKeys.Should().Contain("locations:1");
        await service.RemoveByPatternAsync("locations:*");
        (await service.ExistsAsync("locations:1")).Should().BeFalse();
    }

    [Theory]
    [InlineData("locations:*", "locations:1", true)]
    [InlineData("locations:*", "vehicles:1", false)]
    [InlineData("*:1", "vehicles:1", true)]
    [InlineData("*:1", "vehicles:10", false)]
    [InlineData("locations:1", "locations:10", false)]
    [InlineData("locations:1", "locations:1", true)]
    [InlineData("*", "anything", true)]
    [InlineData("a*b*c", "axxbyyc", true)]
    [InlineData("a*b*c", "axxbyy", false)]
    [InlineData("Locations:*", "locations:1", false)]
    [InlineData("", "", true)]
    [InlineData("", "a", false)]
    public void MatchesPattern_HandlesWildcardsOrdinally(string pattern, string key, bool expected)
    {
        MemoryCacheService.MatchesPattern(pattern, key).Should().Be(expected);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition was not met before the timeout.");

            await Task.Delay(10);
        }
    }
}
