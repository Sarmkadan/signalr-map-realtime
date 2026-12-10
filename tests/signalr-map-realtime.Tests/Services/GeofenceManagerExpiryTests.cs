#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Tests.Services;

using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SignalRMapRealtime.Domain.Models;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Services;
using Xunit;

/// <summary>
/// Tests for expiry purging in <see cref="GeofenceManager"/>: a zone leaves the expiry cache only after its
/// removal succeeds, failed removals are retried on the next pass, and overlapping or post-dispose passes do nothing.
/// </summary>
public class GeofenceManagerExpiryTests
{
    [Fact]
    public async Task PurgeExpiredZonesAsync_RemovalThrows_KeepsZoneTrackedAndRetriesOnNextPass()
    {
        var service = new FakeGeofenceService { FailNextRemoval = true };
        using var manager = new GeofenceManager(service, NullLogger<GeofenceManager>.Instance);
        var zone = await manager.RegisterWithExpiryAsync(CircleDto(), TimeSpan.Zero);

        Func<Task> firstPass = () => manager.PurgeExpiredZonesAsync();
        await firstPass.Should().NotThrowAsync("removal failures are logged and must not escape the purge");

        service.RemoveCalls.Should().Be(1);
        service.Zones.Should().ContainKey(zone.Id, "the failed removal must leave the zone active in the service");

        await manager.PurgeExpiredZonesAsync();

        service.RemoveCalls.Should().Be(2, "the entry was kept, so the next pass retries the removal");
        service.Zones.Should().NotContainKey(zone.Id);
    }

    [Fact]
    public async Task PurgeExpiredZonesAsync_RemovalSucceeded_StopsTrackingZone()
    {
        var service = new FakeGeofenceService();
        using var manager = new GeofenceManager(service, NullLogger<GeofenceManager>.Instance);
        await manager.RegisterWithExpiryAsync(CircleDto(), TimeSpan.Zero);

        await manager.PurgeExpiredZonesAsync();
        await manager.PurgeExpiredZonesAsync();

        service.RemoveCalls.Should().Be(1, "a successfully removed zone must no longer be retried");
    }

    [Fact]
    public async Task PurgeExpiredZonesAsync_RemovalReturnsFalse_KeepsZoneTrackedForRetry()
    {
        var service = new FakeGeofenceService { ReturnFalseNextRemoval = true };
        using var manager = new GeofenceManager(service, NullLogger<GeofenceManager>.Instance);
        await manager.RegisterWithExpiryAsync(CircleDto(), TimeSpan.Zero);

        await manager.PurgeExpiredZonesAsync();
        await manager.PurgeExpiredZonesAsync();

        service.RemoveCalls.Should().Be(2, "a removal that returns false is not a success, so it is retried");
    }

    [Fact]
    public async Task PurgeExpiredZonesAsync_OverlappingPass_IsSkipped()
    {
        var gate = new TaskCompletionSource();
        var service = new FakeGeofenceService { Gate = gate };
        using var manager = new GeofenceManager(service, NullLogger<GeofenceManager>.Instance);
        await manager.RegisterWithExpiryAsync(CircleDto(), TimeSpan.Zero);

        var running = manager.PurgeExpiredZonesAsync();
        await WaitUntilAsync(() => service.RemoveCalls == 1);

        var overlapping = manager.PurgeExpiredZonesAsync();
        await overlapping.WaitAsync(TimeSpan.FromSeconds(5));

        service.RemoveCalls.Should().Be(1, "an overlapping pass must return without removing anything");

        gate.SetResult();
        await running;

        service.RemoveCalls.Should().Be(1);
        service.Zones.Should().BeEmpty();
    }

    [Fact]
    public async Task PurgeExpiredZonesAsync_AfterDispose_DoesNothing()
    {
        var service = new FakeGeofenceService();
        var manager = new GeofenceManager(service, NullLogger<GeofenceManager>.Instance);
        await manager.RegisterWithExpiryAsync(CircleDto(), TimeSpan.Zero);
        manager.Dispose();

        await manager.PurgeExpiredZonesAsync();

        service.RemoveCalls.Should().Be(0);
    }

    private static CreateGeofenceDto CircleDto() => new()
    {
        Name = "expiry-circle",
        Type = GeofenceType.Circle,
        CenterLatitude = 50.45,
        CenterLongitude = 30.52,
        RadiusKm = 1.0,
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException("Condition was not met in time.");

            await Task.Delay(10);
        }
    }

    /// <summary>
    /// In-memory <see cref="IGeofenceService"/> whose removals can be told to throw once, return false once,
    /// or block until a gate is opened.
    /// </summary>
    private sealed class FakeGeofenceService : IGeofenceService
    {
        public ConcurrentDictionary<Guid, GeofenceDto> Zones { get; } = new();
        public int RemoveCalls;
        public bool FailNextRemoval;
        public bool ReturnFalseNextRemoval;
        public TaskCompletionSource? Gate;

        public Task<GeofenceDto> RegisterZoneAsync(CreateGeofenceDto dto, CancellationToken cancellationToken = default)
        {
            var zone = new GeofenceDto { Id = Guid.NewGuid(), Name = dto.Name };
            Zones[zone.Id] = zone;
            return Task.FromResult(zone);
        }

        public async Task<bool> RemoveZoneAsync(Guid id, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref RemoveCalls);

            if (Gate is not null)
                await Gate.Task;

            if (FailNextRemoval)
            {
                FailNextRemoval = false;
                throw new InvalidOperationException("Simulated transient removal failure.");
            }

            if (ReturnFalseNextRemoval)
            {
                ReturnFalseNextRemoval = false;
                return false;
            }

            return Zones.TryRemove(id, out _);
        }

        public Task<IReadOnlyList<GeofenceDto>> GetActiveZonesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<GeofenceDto>>(Zones.Values.ToList());

        public Task<IReadOnlyList<GeofenceAlertDto>> CheckLocationAsync(
            Guid vehicleId, double latitude, double longitude, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<GeofenceAlertDto>>(Array.Empty<GeofenceAlertDto>());
    }
}
