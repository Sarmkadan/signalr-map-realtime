#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Tests.Services;

using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using SignalRMapRealtime.Configuration;
using SignalRMapRealtime.Services;
using Xunit;

/// <summary>
/// Tests for the stale window calculation and the DI registration of <see cref="VehicleStaleDetectionService"/>.
/// </summary>
public class VehicleStaleDetectionServiceTests
{
    [Theory]
    [InlineData(30, 60)]
    [InlineData(1, 2)]
    [InlineData(59, 118)]
    [InlineData(60, 120)]
    [InlineData(90, 180)]
    public void StaleWindow_IsIntervalTimesMultiplierInSeconds_WithoutIntegerTruncation(int intervalSeconds, int expectedWindowSeconds)
    {
        // Arrange
        var service = CreateService(intervalSeconds);

        // Act
        var window = GetStaleWindow(service);

        // Assert
        window.Should().Be(TimeSpan.FromSeconds(expectedWindowSeconds));
    }

    [Fact]
    public void StaleWindow_ForThirtySecondInterval_IsNonZero()
    {
        // Arrange
        var service = CreateService(30);

        // Act
        var window = GetStaleWindow(service);

        // Assert
        window.Should().BeGreaterThan(TimeSpan.Zero);
        window.TotalMinutes.Should().Be(1.0);
    }

    [Fact]
    public void AddVehicleStaleDetectionService_RegistersSingleInstance_ResolvableAsHostedServiceAndDirectly()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IOptions<SignalrMapRealtimeOptions>>(Options.Create(new SignalrMapRealtimeOptions()));
        services.AddVehicleStaleDetectionService();

        using var provider = services.BuildServiceProvider();

        // Act
        var direct = provider.GetRequiredService<VehicleStaleDetectionService>();
        var hosted = provider.GetServices<IHostedService>().OfType<VehicleStaleDetectionService>().ToList();

        // Assert
        hosted.Should().ContainSingle().Which.Should().BeSameAs(direct);
    }

    [Fact]
    public void AddVehicleStaleDetectionService_ResolvesSameInstance_WhenOtherHostedServicesFollow()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IOptions<SignalrMapRealtimeOptions>>(Options.Create(new SignalrMapRealtimeOptions()));
        services.AddVehicleStaleDetectionService();
        services.AddSingleton<IHostedService>(Substitute.For<IHostedService>());

        using var provider = services.BuildServiceProvider();

        // Act
        var direct = provider.GetRequiredService<VehicleStaleDetectionService>();
        var hosted = provider.GetServices<IHostedService>().OfType<VehicleStaleDetectionService>().ToList();

        // Assert
        hosted.Should().ContainSingle().Which.Should().BeSameAs(direct);
    }

    [Fact]
    public void AddVehicleStaleDetectionService_ResolvesSameInstance_FromScope()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IOptions<SignalrMapRealtimeOptions>>(Options.Create(new SignalrMapRealtimeOptions()));
        services.AddVehicleStaleDetectionService();

        using var provider = services.BuildServiceProvider();
        var root = provider.GetRequiredService<VehicleStaleDetectionService>();

        // Act
        using var scope = provider.CreateScope();
        var scoped = scope.ServiceProvider.GetRequiredService<VehicleStaleDetectionService>();

        // Assert
        scoped.Should().BeSameAs(root);
    }

    private static VehicleStaleDetectionService CreateService(int locationUpdateIntervalSeconds)
    {
        var options = new SignalrMapRealtimeOptions
        {
            AppInfo = { LocationUpdateIntervalSeconds = locationUpdateIntervalSeconds }
        };

        return new VehicleStaleDetectionService(
            NullLogger<VehicleStaleDetectionService>.Instance,
            Substitute.For<IServiceScopeFactory>(),
            Options.Create(options));
    }

    /// <summary>
    /// Reads the private <c>StaleWindow</c> property. It is not exposed publicly, and the project has no InternalsVisibleTo.
    /// </summary>
    private static TimeSpan GetStaleWindow(VehicleStaleDetectionService service)
    {
        var property = typeof(VehicleStaleDetectionService).GetProperty("StaleWindow", BindingFlags.Instance | BindingFlags.NonPublic);
        property.Should().NotBeNull();

        return (TimeSpan)property!.GetValue(service)!;
    }
}
