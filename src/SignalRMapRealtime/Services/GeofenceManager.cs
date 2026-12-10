#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Services;

using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using SignalRMapRealtime.Domain.Models;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Events;

/// <summary>
/// High-level geofence lifecycle manager that coordinates zone registration,
/// bulk evaluation, and expiration across the system.
/// </summary>
public sealed class GeofenceManager : IDisposable
{
    /// <summary>Minimum number of vertices a polygon zone must have.</summary>
    public const int MinimumPolygonVertices = 3;

    private const string PolygonParam = nameof(CreateGeofenceDto.PolygonCoordinates);
    private const string PositionsParam = "positions";

    private readonly IGeofenceService _geofenceService;
    private readonly ILogger<GeofenceManager> _logger;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _zoneExpiry = new();
    private readonly Timer _expiryTimer;
    private int _purgeInProgress;
    private volatile bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="GeofenceManager"/> class.</summary>
    /// <param name="geofenceService">Underlying geofence service for zone operations.</param>
    /// <param name="logger">Logger instance.</param>
    public GeofenceManager(IGeofenceService geofenceService, ILogger<GeofenceManager> logger)
    {
        _geofenceService = geofenceService ?? throw new ArgumentNullException(nameof(geofenceService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _expiryTimer = new Timer(PurgeExpiredZones, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    /// <summary>
    /// Registers a geofence zone with an optional time-to-live.
    /// When <paramref name="ttl"/> is provided the zone is automatically removed after expiration.
    /// </summary>
    /// <param name="dto">Zone creation parameters.</param>
    /// <param name="ttl">Optional duration after which the zone expires.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The registered zone DTO.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="dto"/> is null, or the zone is a polygon with null <c>PolygonCoordinates</c>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A polygon has blank or malformed coordinates, or fewer than <see cref="MinimumPolygonVertices"/> vertices.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">A latitude or longitude is outside its valid range.</exception>
    public async Task<GeofenceDto> RegisterWithExpiryAsync(
        CreateGeofenceDto dto,
        TimeSpan? ttl = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ValidateZoneGeometry(dto);

        var zone = await _geofenceService.RegisterZoneAsync(dto, cancellationToken);

        if (ttl.HasValue)
        {
            _zoneExpiry[zone.Id] = DateTimeOffset.UtcNow.Add(ttl.Value);
            _logger.LogInformation("Zone {ZoneId} registered with TTL {Ttl}", zone.Id, ttl.Value);
        }
        else
        {
            _logger.LogInformation("Zone {ZoneId} registered without expiry", zone.Id);
        }

        return zone;
    }

    /// <summary>
    /// Evaluates a batch of vehicle positions against all active geofence zones.
    /// </summary>
    /// <param name="positions">Collection of vehicle-id to coordinate pairs. Each vehicle may appear once.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Dictionary mapping vehicle IDs to their geofence alert lists.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="positions"/> is null.</exception>
    /// <exception cref="ArgumentException">A vehicle id appears more than once in the batch.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A latitude or longitude is outside its valid range.</exception>
    /// <remarks>
    /// The whole batch is validated before any position is evaluated, so an invalid entry
    /// never leaves the batch partially applied.
    /// </remarks>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<GeofenceAlertDto>>> EvaluateBatchAsync(
        IEnumerable<(Guid VehicleId, double Latitude, double Longitude)> positions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(positions);

        var batch = positions.ToList();
        ValidateBatch(batch);

        var results = new ConcurrentDictionary<Guid, IReadOnlyList<GeofenceAlertDto>>();

        var tasks = batch.Select(async pos =>
        {
            var alerts = await _geofenceService.CheckLocationAsync(pos.VehicleId, pos.Latitude, pos.Longitude, cancellationToken);
            results[pos.VehicleId] = alerts;
        });

        await Task.WhenAll(tasks);

        _logger.LogDebug("Batch evaluation completed for {Count} vehicles", results.Count);
        return results;
    }

    /// <summary>
    /// Returns zones that are currently active and have not expired.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Read-only list of non-expired active zones.</returns>
    public async Task<IReadOnlyList<GeofenceDto>> GetNonExpiredZonesAsync(CancellationToken cancellationToken = default)
    {
        var zones = await _geofenceService.GetActiveZonesAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;

        return zones
            .Where(z => !_zoneExpiry.TryGetValue(z.Id, out var expiry) || expiry > now)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// Removes all zones and clears the expiry cache.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Number of zones removed.</returns>
    public async Task<int> RemoveAllZonesAsync(CancellationToken cancellationToken = default)
    {
        var zones = await _geofenceService.GetActiveZonesAsync(cancellationToken);
        var count = 0;

        foreach (var zone in zones)
        {
            if (await _geofenceService.RemoveZoneAsync(zone.Id, cancellationToken))
            {
                _zoneExpiry.TryRemove(zone.Id, out _);
                count++;
            }
        }

        _logger.LogInformation("Removed {Count} geofence zones", count);
        return count;
    }

    private static void ValidateZoneGeometry(CreateGeofenceDto dto)
    {
        if (dto.CenterLatitude.HasValue)
            ValidateLatitude(dto.CenterLatitude.Value, nameof(CreateGeofenceDto.CenterLatitude));

        if (dto.CenterLongitude.HasValue)
            ValidateLongitude(dto.CenterLongitude.Value, nameof(CreateGeofenceDto.CenterLongitude));

        if (dto.Type == GeofenceType.Polygon)
            ValidatePolygon(dto.PolygonCoordinates);
    }

    private static void ValidatePolygon(string? coordinates)
    {
        if (coordinates is null)
            throw new ArgumentNullException(PolygonParam,
                "Polygon zones require PolygonCoordinates; the value was null.");

        if (string.IsNullOrWhiteSpace(coordinates))
            throw new ArgumentException(
                $"Polygon zones require at least {MinimumPolygonVertices} vertices; PolygonCoordinates is blank.",
                PolygonParam);

        var vertexCount = 0;
        foreach (var pair in coordinates.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split(',');
            if (parts.Length != 2
                || !double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                || !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
            {
                throw new ArgumentException(
                    $"Malformed polygon vertex '{pair.Trim()}'; expected 'latitude,longitude' in invariant decimal format.",
                    PolygonParam);
            }

            ValidateLatitude(lat, PolygonParam);
            ValidateLongitude(lon, PolygonParam);
            vertexCount++;
        }

        if (vertexCount < MinimumPolygonVertices)
            throw new ArgumentException(
                $"Polygon zones require at least {MinimumPolygonVertices} vertices; got {vertexCount}.",
                PolygonParam);
    }

    private static void ValidateBatch(List<(Guid VehicleId, double Latitude, double Longitude)> batch)
    {
        var seen = new HashSet<Guid>();

        foreach (var pos in batch)
        {
            ValidateLatitude(pos.Latitude, PositionsParam);
            ValidateLongitude(pos.Longitude, PositionsParam);

            if (!seen.Add(pos.VehicleId))
                throw new ArgumentException(
                    $"Duplicate vehicle id {pos.VehicleId} in batch; each vehicle may appear only once.",
                    PositionsParam);
        }
    }

    private static void ValidateLatitude(double value, string paramName)
    {
        if (!double.IsFinite(value))
            throw new ArgumentException($"Latitude must be a finite number; got {value}.", paramName);

        if (value < -90.0 || value > 90.0)
            throw new ArgumentOutOfRangeException(paramName, value, "Latitude must be between -90 and 90 degrees.");
    }

    private static void ValidateLongitude(double value, string paramName)
    {
        if (!double.IsFinite(value))
            throw new ArgumentException($"Longitude must be a finite number; got {value}.", paramName);

        if (value < -180.0 || value > 180.0)
            throw new ArgumentOutOfRangeException(paramName, value, "Longitude must be between -180 and 180 degrees.");
    }

    /// <summary>Timer callback. Starts a purge pass without waiting for it; the pass handles its own failures.</summary>
    private void PurgeExpiredZones(object? state) => _ = PurgeExpiredZonesAsync();

    /// <summary>
    /// Removes expired zones from the geofence service. A zone stops being tracked only after its removal
    /// succeeds; a zone whose removal throws or returns <c>false</c> keeps its expiry entry and is retried on the next pass.
    /// </summary>
    /// <returns>
    /// A task that completes when this pass ends. It completes immediately, doing nothing, if another pass is
    /// still running or the manager has been disposed. It does not throw for removal failures.
    /// </returns>
    internal async Task PurgeExpiredZonesAsync()
    {
        if (_disposed || Interlocked.CompareExchange(ref _purgeInProgress, 1, 0) != 0)
            return;

        try
        {
            var now = DateTimeOffset.UtcNow;
            var expired = _zoneExpiry.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList();

            foreach (var zoneId in expired)
            {
                if (_disposed) break;

                try
                {
                    if (!await _geofenceService.RemoveZoneAsync(zoneId))
                    {
                        _logger.LogWarning("Geofence zone {ZoneId} was not removed on expiry; will retry on next purge", zoneId);
                        continue;
                    }

                    _zoneExpiry.TryRemove(zoneId, out _);
                    _logger.LogInformation("Auto-expired geofence zone {ZoneId}", zoneId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to auto-expire geofence zone {ZoneId}; will retry on next purge", zoneId);
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _purgeInProgress, 0);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _expiryTimer.Dispose();
        _zoneExpiry.Clear();
        _disposed = true;
    }
}
