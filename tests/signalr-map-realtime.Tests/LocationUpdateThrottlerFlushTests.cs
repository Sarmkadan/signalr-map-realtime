using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using SignalRMapRealtime.Configuration;
using SignalRMapRealtime.Domain.Enums;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Hubs;
using SignalRMapRealtime.Services;
using Xunit;

namespace SignalRMapRealtime.Tests;

public class LocationUpdateThrottlerFlushTests
{
    private const int VehicleId = 42;
    private static readonly TimeSpan BroadcastTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task AddToBuffer_FlushesLatestUpdate_AndKeepsFlushingLaterUpdates()
    {
        // Arrange - zero interval so the per-asset throttle never suppresses updates for this test
        var sent = new ConcurrentQueue<(string Method, object? Payload)>();
        var clientProxy = Substitute.For<IClientProxy>();
        clientProxy
            .SendCoreAsync(Arg.Any<string>(), Arg.Any<object?[]>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                sent.Enqueue((call.ArgAt<string>(0), call.ArgAt<object?[]>(1)[0]));
                return Task.CompletedTask;
            });

        var hubContext = Substitute.For<IHubContext<LocationHub>>();
        hubContext.Clients.Group($"vehicle-{VehicleId}").Returns(clientProxy);

        var options = new ThrottleOptions
        {
            Enabled = true,
            DeliveryVanIntervalSeconds = 0,
            CoalesceFlushIntervalMilliseconds = 50
        };

        using var throttler = new LocationUpdateThrottler(
            Options.Create(options),
            Substitute.For<ILogger<LocationUpdateThrottler>>(),
            hubContext);

        var first = CreateLocation(latitude: 1.0);
        var second = CreateLocation(latitude: 2.0);

        // Act - buffer two updates; the latest one must reach subscribers
        throttler.AddToBuffer(first, AssetType.DeliveryVan).Should().BeTrue();
        throttler.AddToBuffer(second, AssetType.DeliveryVan).Should().BeTrue();

        // Assert
        await WaitForBroadcastAsync(sent, "LocationUpdated", second);
        await WaitForBroadcastAsync(sent, "VehicleLocationUpdated", second);

        // Act - buffer another update after the first flush; the flush loop must still deliver it
        var third = CreateLocation(latitude: 3.0);
        throttler.AddToBuffer(third, AssetType.DeliveryVan).Should().BeTrue();

        // Assert
        await WaitForBroadcastAsync(sent, "LocationUpdated", third);
        await WaitForBroadcastAsync(sent, "VehicleLocationUpdated", third);
    }

    [Fact]
    public void AddToBuffer_WhenDisabled_BroadcastsEveryUpdateWithoutCoalescing()
    {
        // Arrange - throttling disabled: no buffering, every update must reach the vehicle group
        var sent = new ConcurrentQueue<(string Method, object? Payload)>();
        var clientProxy = Substitute.For<IClientProxy>();
        clientProxy
            .SendCoreAsync(Arg.Any<string>(), Arg.Any<object?[]>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                sent.Enqueue((call.ArgAt<string>(0), call.ArgAt<object?[]>(1)[0]));
                return Task.CompletedTask;
            });

        var hubContext = Substitute.For<IHubContext<LocationHub>>();
        hubContext.Clients.Group($"vehicle-{VehicleId}").Returns(clientProxy);

        using var throttler = new LocationUpdateThrottler(
            Options.Create(new ThrottleOptions { Enabled = false }),
            Substitute.For<ILogger<LocationUpdateThrottler>>(),
            hubContext);

        var first = CreateLocation(latitude: 1.0);
        var second = CreateLocation(latitude: 2.0);

        // Act - two updates in a row, both inside what would be a throttle window
        throttler.AddToBuffer(first, AssetType.FixedAsset).Should().BeTrue();
        throttler.AddToBuffer(second, AssetType.FixedAsset).Should().BeTrue();

        // Assert - each update is sent on both events, in arrival order, with nothing dropped
        sent.ToArray().Should().Equal(
            ("LocationUpdated", (object?)first),
            ("VehicleLocationUpdated", first),
            ("LocationUpdated", second),
            ("VehicleLocationUpdated", second));
    }

    private static LocationDto CreateLocation(double latitude) => new()
    {
        VehicleId = VehicleId,
        Latitude = latitude,
        Longitude = 0,
        RecordedAt = DateTime.UtcNow,
        CreatedAt = DateTime.UtcNow
    };

    private static async Task WaitForBroadcastAsync(
        ConcurrentQueue<(string Method, object? Payload)> sent,
        string method,
        LocationDto expected)
    {
        var deadline = DateTime.UtcNow + BroadcastTimeout;

        while (!WasBroadcast(sent, method, expected) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        WasBroadcast(sent, method, expected).Should().BeTrue(
            $"{method} should carry the expected update within {BroadcastTimeout.TotalSeconds} seconds");
    }

    private static bool WasBroadcast(
        ConcurrentQueue<(string Method, object? Payload)> sent,
        string method,
        LocationDto expected) =>
        sent.Any(entry => entry.Method == method && ReferenceEquals(entry.Payload, expected));
}
