#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Tests.Services;

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SignalRMapRealtime.Domain.Models;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Services;
using Xunit;

/// <summary>
/// Tests for the input guard clauses on <see cref="GeofenceManager"/>: null inputs,
/// polygon vertex count and format, latitude/longitude ranges, and duplicate vehicle ids in batches.
/// </summary>
public class GeofenceManagerTests : IDisposable
{
    private readonly IGeofenceService _geofenceService;
    private readonly GeofenceManager _manager;

    public GeofenceManagerTests()
    {
        _geofenceService = Substitute.For<IGeofenceService>();
        _geofenceService
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult(new GeofenceDto
            {
                Id = Guid.NewGuid(),
                Name = ci.Arg<CreateGeofenceDto>().Name,
            }));
        _geofenceService
            .CheckLocationAsync(Arg.Any<Guid>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<GeofenceAlertDto>>(Array.Empty<GeofenceAlertDto>()));

        _manager = new GeofenceManager(_geofenceService, NullLogger<GeofenceManager>.Instance);
    }

    public void Dispose() => _manager.Dispose();

    private static CreateGeofenceDto PolygonDto(string? coordinates) => new()
    {
        Name = "test-polygon",
        Type = GeofenceType.Polygon,
        PolygonCoordinates = coordinates,
    };

    private static CreateGeofenceDto CircleDto(double? latitude, double? longitude) => new()
    {
        Name = "test-circle",
        Type = GeofenceType.Circle,
        CenterLatitude = latitude,
        CenterLongitude = longitude,
        RadiusKm = 1.0,
    };

    // ---- RegisterWithExpiryAsync: null input -------------------------------

    [Fact]
    public async Task RegisterWithExpiryAsync_NullDto_ThrowsArgumentNullException()
    {
        Func<Task> act = () => _manager.RegisterWithExpiryAsync(null!);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("dto");
        await _geofenceService.DidNotReceive()
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RegisterWithExpiryAsync_PolygonWithNullCoordinates_ThrowsArgumentNullException()
    {
        Func<Task> act = () => _manager.RegisterWithExpiryAsync(PolygonDto(null));

        await act.Should().ThrowAsync<ArgumentNullException>()
            .WithParameterName("PolygonCoordinates")
            .WithMessage("*PolygonCoordinates*null*");
        await _geofenceService.DidNotReceive()
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>());
    }

    // ---- RegisterWithExpiryAsync: polygon vertex count ---------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RegisterWithExpiryAsync_PolygonWithBlankCoordinates_ThrowsArgumentException(string coordinates)
    {
        Func<Task> act = () => _manager.RegisterWithExpiryAsync(PolygonDto(coordinates));

        await act.Should().ThrowAsync<ArgumentException>()
            .WithParameterName("PolygonCoordinates")
            .WithMessage("*at least 3 vertices*");
        await _geofenceService.DidNotReceive()
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("10,20")]
    [InlineData("10,20;11,21")]
    [InlineData("10,20;11,21;")]
    public async Task RegisterWithExpiryAsync_PolygonWithFewerThanThreeVertices_ThrowsArgumentException(string coordinates)
    {
        Func<Task> act = () => _manager.RegisterWithExpiryAsync(PolygonDto(coordinates));

        await act.Should().ThrowAsync<ArgumentException>()
            .WithParameterName("PolygonCoordinates")
            .WithMessage("*at least 3 vertices*got*");
        await _geofenceService.DidNotReceive()
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>());
    }

    // ---- RegisterWithExpiryAsync: malformed vertices -----------------------

    [Theory]
    [InlineData("10,20;11;12,22;13,23")]
    [InlineData("10,20;abc,21;12,22;13,23")]
    [InlineData("10,20,30;11,21;12,22;13,23")]
    public async Task RegisterWithExpiryAsync_PolygonWithMalformedVertex_ThrowsArgumentException(string coordinates)
    {
        Func<Task> act = () => _manager.RegisterWithExpiryAsync(PolygonDto(coordinates));

        await act.Should().ThrowAsync<ArgumentException>()
            .WithParameterName("PolygonCoordinates")
            .WithMessage("*Malformed polygon vertex*");
        await _geofenceService.DidNotReceive()
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>());
    }

    // ---- RegisterWithExpiryAsync: latitude / longitude ranges --------------

    [Theory]
    [InlineData("NaN,20;11,21;12,22")]
    [InlineData("10,NaN;11,21;12,22")]
    [InlineData("Infinity,20;11,21;12,22")]
    public async Task RegisterWithExpiryAsync_PolygonWithNonFiniteVertex_ThrowsArgumentException(string coordinates)
    {
        Func<Task> act = () => _manager.RegisterWithExpiryAsync(PolygonDto(coordinates));

        await act.Should().ThrowAsync<ArgumentException>()
            .Where(ex => ex.GetType() == typeof(ArgumentException))
            .WithMessage("*finite number*");
        await _geofenceService.DidNotReceive()
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("91,20;11,21;12,22")]
    [InlineData("-90.5,20;11,21;12,22")]
    public async Task RegisterWithExpiryAsync_PolygonWithLatitudeOutOfRange_ThrowsArgumentOutOfRangeException(string coordinates)
    {
        Func<Task> act = () => _manager.RegisterWithExpiryAsync(PolygonDto(coordinates));

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>()
            .WithMessage("*Latitude must be between -90 and 90*");
        await _geofenceService.DidNotReceive()
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("10,181;11,21;12,22")]
    [InlineData("10,-180.5;11,21;12,22")]
    public async Task RegisterWithExpiryAsync_PolygonWithLongitudeOutOfRange_ThrowsArgumentOutOfRangeException(string coordinates)
    {
        Func<Task> act = () => _manager.RegisterWithExpiryAsync(PolygonDto(coordinates));

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>()
            .WithMessage("*Longitude must be between -180 and 180*");
        await _geofenceService.DidNotReceive()
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(double.NaN, 10.0)]
    [InlineData(10.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 10.0)]
    public async Task RegisterWithExpiryAsync_CircleWithNonFiniteCentre_ThrowsArgumentException(double latitude, double longitude)
    {
        Func<Task> act = () => _manager.RegisterWithExpiryAsync(CircleDto(latitude, longitude));

        await act.Should().ThrowAsync<ArgumentException>()
            .Where(ex => ex.GetType() == typeof(ArgumentException))
            .WithMessage("*finite number*");
        await _geofenceService.DidNotReceive()
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(90.5, 10.0)]
    [InlineData(-91.0, 10.0)]
    [InlineData(10.0, 180.5)]
    [InlineData(10.0, -181.0)]
    public async Task RegisterWithExpiryAsync_CircleWithCentreOutOfRange_ThrowsArgumentOutOfRangeException(double latitude, double longitude)
    {
        Func<Task> act = () => _manager.RegisterWithExpiryAsync(CircleDto(latitude, longitude));

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        await _geofenceService.DidNotReceive()
            .RegisterZoneAsync(Arg.Any<CreateGeofenceDto>(), Arg.Any<CancellationToken>());
    }

    // ---- RegisterWithExpiryAsync: valid input passes through ---------------

    [Fact]
    public async Task RegisterWithExpiryAsync_ValidTriangle_ForwardsToService()
    {
        var dto = PolygonDto("10,20;11,21;12,22");

        var zone = await _manager.RegisterWithExpiryAsync(dto, TimeSpan.FromHours(1));

        zone.Name.Should().Be("test-polygon");
        await _geofenceService.Received(1)
            .RegisterZoneAsync(dto, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RegisterWithExpiryAsync_CircleWithoutCentre_ForwardsToService()
    {
        // Centre coordinates are optional at this layer; the service decides whether they are required.
        var dto = CircleDto(null, null);

        await _manager.RegisterWithExpiryAsync(dto);

        await _geofenceService.Received(1)
            .RegisterZoneAsync(dto, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RegisterWithExpiryAsync_PolygonWithBoundaryCoordinates_IsAccepted()
    {
        // The extreme legal values are inclusive.
        var dto = PolygonDto("-90,-180;90,180;0,0");

        await _manager.RegisterWithExpiryAsync(dto);

        await _geofenceService.Received(1)
            .RegisterZoneAsync(dto, Arg.Any<CancellationToken>());
    }

    // ---- EvaluateBatchAsync guards -----------------------------------------

    [Fact]
    public async Task EvaluateBatchAsync_NullPositions_ThrowsArgumentNullException()
    {
        Func<Task> act = () => _manager.EvaluateBatchAsync(null!);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("positions");
        await _geofenceService.DidNotReceive()
            .CheckLocationAsync(Arg.Any<Guid>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(double.NaN, 20.0)]
    [InlineData(10.0, double.NaN)]
    [InlineData(double.NegativeInfinity, 20.0)]
    public async Task EvaluateBatchAsync_NonFiniteCoordinate_ThrowsArgumentException(double latitude, double longitude)
    {
        var batch = new[] { (Guid.NewGuid(), latitude, longitude) };

        Func<Task> act = () => _manager.EvaluateBatchAsync(batch);

        await act.Should().ThrowAsync<ArgumentException>()
            .Where(ex => ex.GetType() == typeof(ArgumentException))
            .WithParameterName("positions")
            .WithMessage("*finite number*");
        await _geofenceService.DidNotReceive()
            .CheckLocationAsync(Arg.Any<Guid>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(91.0, 20.0)]
    [InlineData(-90.01, 20.0)]
    [InlineData(10.0, 180.01)]
    [InlineData(10.0, -180.01)]
    public async Task EvaluateBatchAsync_CoordinateOutOfRange_ThrowsArgumentOutOfRangeException(double latitude, double longitude)
    {
        var batch = new[] { (Guid.NewGuid(), latitude, longitude) };

        Func<Task> act = () => _manager.EvaluateBatchAsync(batch);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>().WithParameterName("positions");
        await _geofenceService.DidNotReceive()
            .CheckLocationAsync(Arg.Any<Guid>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EvaluateBatchAsync_InvalidEntryAfterValidOnes_EvaluatesNothing()
    {
        // The bad entry is last; the valid ones before it must not be evaluated either.
        var batch = new[]
        {
            (Guid.NewGuid(), 10.0, 20.0),
            (Guid.NewGuid(), 11.0, 21.0),
            (Guid.NewGuid(), 95.0, 21.0),
        };

        Func<Task> act = () => _manager.EvaluateBatchAsync(batch);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        await _geofenceService.DidNotReceive()
            .CheckLocationAsync(Arg.Any<Guid>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EvaluateBatchAsync_DuplicateVehicleId_ThrowsArgumentException()
    {
        var vehicleId = Guid.NewGuid();
        var batch = new[]
        {
            (vehicleId, 10.0, 20.0),
            (Guid.NewGuid(), 11.0, 21.0),
            (vehicleId, 12.0, 22.0),
        };

        Func<Task> act = () => _manager.EvaluateBatchAsync(batch);

        await act.Should().ThrowAsync<ArgumentException>()
            .WithParameterName("positions")
            .WithMessage($"*Duplicate vehicle id {vehicleId}*");
        await _geofenceService.DidNotReceive()
            .CheckLocationAsync(Arg.Any<Guid>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EvaluateBatchAsync_ValidBatch_EvaluatesEveryVehicle()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var batch = new[]
        {
            (first, 10.0, 20.0),
            (second, -90.0, -180.0),
        };

        var results = await _manager.EvaluateBatchAsync(batch);

        results.Should().HaveCount(2);
        results.Should().ContainKey(first);
        results.Should().ContainKey(second);
        await _geofenceService.Received(1)
            .CheckLocationAsync(first, 10.0, 20.0, Arg.Any<CancellationToken>());
        await _geofenceService.Received(1)
            .CheckLocationAsync(second, -90.0, -180.0, Arg.Any<CancellationToken>());
    }
}
