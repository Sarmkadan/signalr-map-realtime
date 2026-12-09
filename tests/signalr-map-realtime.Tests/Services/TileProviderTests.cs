#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Tests.Services;

using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NSubstitute;
using SignalRMapRealtime.Services;
using Xunit;

/// <summary>
/// Tests for TileProvider input validation: zoom bounds, tile x/y within 2^z,
/// non-null/non-empty URL template and subdomains, and the max tiles per request limit.
/// </summary>
public class TileProviderTests : IDisposable
{
    private const string DefaultTemplate = "https://{s}.tile.example.com/{z}/{x}/{y}.png";

    private readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());
    private readonly ILogger<TileProvider> _logger = Substitute.For<ILogger<TileProvider>>();

    private TileProvider CreateProvider(
        string urlTemplate = DefaultTemplate,
        string[]? subdomains = null,
        int maxTilesPerRequest = TileProvider.DefaultMaxTilesPerRequest)
        => new(_cache, _logger, urlTemplate, subdomains, maxTilesPerRequest);

    public void Dispose() => _cache.Dispose();

    // ----- Constructor: data sources -----

    [Fact]
    public void Constructor_NullCache_ThrowsArgumentNullException()
    {
        var act = () => new TileProvider(null!, _logger);

        act.Should().Throw<ArgumentNullException>().WithParameterName("cache");
    }

    [Fact]
    public void Constructor_NullLogger_ThrowsArgumentNullException()
    {
        var act = () => new TileProvider(_cache, null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("logger");
    }

    [Fact]
    public void Constructor_NullUrlTemplate_ThrowsArgumentNullException()
    {
        var act = () => new TileProvider(_cache, _logger, null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("urlTemplate");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_EmptyOrWhitespaceUrlTemplate_ThrowsArgumentException(string template)
    {
        var act = () => CreateProvider(urlTemplate: template);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("urlTemplate")
            .WithMessage("*must not be empty*");
    }

    [Theory]
    [InlineData("https://tiles.example.com/{x}/{y}.png", "{z}")]
    [InlineData("https://tiles.example.com/{z}/{y}.png", "{x}")]
    [InlineData("https://tiles.example.com/{z}/{x}.png", "{y}")]
    public void Constructor_UrlTemplateMissingPlaceholder_ThrowsArgumentException(string template, string missing)
    {
        var act = () => CreateProvider(urlTemplate: template);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("urlTemplate")
            .WithMessage($"*{missing}*");
    }

    [Fact]
    public void Constructor_NullSubdomains_UsesDefaultRotation()
    {
        using var provider = CreateProvider(
            urlTemplate: "https://{s}.tile.example.com/{z}/{x}/{y}.png",
            subdomains: null);

        var url = provider.GetTileUrl(1, 0, 0);

        url.Should().BeOneOf(
            "https://a.tile.example.com/1/0/0.png",
            "https://b.tile.example.com/1/0/0.png",
            "https://c.tile.example.com/1/0/0.png");
    }

    [Fact]
    public void Constructor_EmptySubdomains_ThrowsArgumentException()
    {
        var act = () => CreateProvider(subdomains: Array.Empty<string>());

        act.Should().Throw<ArgumentException>()
            .WithParameterName("subdomains")
            .WithMessage("*at least one value*");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_BlankSubdomainEntry_ThrowsArgumentExceptionWithIndex(string blank)
    {
        var act = () => CreateProvider(subdomains: new[] { "a", blank });

        act.Should().Throw<ArgumentException>()
            .WithParameterName("subdomains")
            .WithMessage("*index 1*");
    }

    [Fact]
    public void Constructor_NullSubdomainEntry_ThrowsArgumentException()
    {
        var act = () => CreateProvider(subdomains: new[] { "a", null! });

        act.Should().Throw<ArgumentException>()
            .WithParameterName("subdomains")
            .WithMessage("*index 1*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NonPositiveMaxTiles_ThrowsArgumentOutOfRange(int max)
    {
        var act = () => CreateProvider(maxTilesPerRequest: max);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("maxTilesPerRequest");
    }

    // ----- Zoom bounds -----

    [Theory]
    [InlineData(-1)]
    [InlineData(20)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void GetTileUrl_ZoomOutOfRange_ThrowsArgumentOutOfRange(int zoom)
    {
        using var provider = CreateProvider();

        var act = () => provider.GetTileUrl(zoom, 0, 0);

        act.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("zoom")
            .WithMessage($"*{zoom}*");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(20)]
    public void LatLonToTile_ZoomOutOfRange_ThrowsArgumentOutOfRange(int zoom)
    {
        using var provider = CreateProvider();

        var act = () => provider.LatLonToTile(0, 0, zoom);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("zoom");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(20)]
    public void GetTilesForBounds_ZoomOutOfRange_ThrowsArgumentOutOfRange(int zoom)
    {
        using var provider = CreateProvider();

        var act = () => provider.GetTilesForBounds(0, 0, 1, 1, zoom);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("zoom");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(19)]
    public void GetTileUrl_ZoomAtBoundary_IsAccepted(int zoom)
    {
        using var provider = CreateProvider();

        var act = () => provider.GetTileUrl(zoom, 0, 0);

        act.Should().NotThrow();
    }

    // ----- Tile x/y within 2^z -----

    [Theory]
    [InlineData(3, 8, 0)]   // x == 2^3
    [InlineData(3, 0, 8)]   // y == 2^3
    [InlineData(3, -1, 0)]
    [InlineData(3, 0, -1)]
    [InlineData(0, 1, 0)]   // zoom 0 only allows 0/0
    [InlineData(0, 0, 1)]
    public void GetTileUrl_CoordinatesOutsideGrid_ThrowsArgumentOutOfRange(int zoom, int x, int y)
    {
        using var provider = CreateProvider();

        var act = () => provider.GetTileUrl(zoom, x, y);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void GetTileUrl_MaxValidCoordinates_AreAccepted()
    {
        using var provider = CreateProvider();

        var url = provider.GetTileUrl(3, 7, 7);

        url.Should().EndWith("/3/7/7.png");
    }

    [Fact]
    public void GetTileUrl_XOutOfRange_MessageIncludesMaxTile()
    {
        using var provider = CreateProvider();

        var act = () => provider.GetTileUrl(2, 4, 0);

        act.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("x")
            .WithMessage("*between 0 and 3*");
    }

    [Theory]
    [InlineData(3, 8, 0)]
    [InlineData(3, 0, -1)]
    public void TileCenterToLatLon_CoordinatesOutsideGrid_ThrowsArgumentOutOfRange(int zoom, int x, int y)
    {
        using var provider = CreateProvider();

        var act = () => provider.TileCenterToLatLon(zoom, x, y);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    // ----- Max output size -----

    [Fact]
    public void GetTilesForBounds_TileCountAboveLimit_ThrowsWithDescriptiveMessage()
    {
        // Zoom 3 whole world = 8x8 = 64 tiles; limit 10.
        using var provider = CreateProvider(maxTilesPerRequest: 10);

        var act = () => provider.GetTilesForBounds(-80, -180, 80, 180, 3);

        act.Should().Throw<ArgumentException>()
            .WithMessage("*64 tiles*maximum of 10*");
    }

    [Fact]
    public void GetTilesForBounds_TileCountEqualToLimit_IsAccepted()
    {
        // Single tile at zoom 0 -> 1 tile; limit 1.
        using var provider = CreateProvider(maxTilesPerRequest: 1);

        var tiles = provider.GetTilesForBounds(-10, -10, 10, 10, 0);

        tiles.Should().ContainSingle().Which.Should().Be((0, 0));
    }

    [Fact]
    public void GetTilesForBounds_DefaultLimit_RejectsLargeWorldQuery()
    {
        // Zoom 6 whole world = 64x64 = 4096 tiles > default 1000.
        using var provider = CreateProvider();

        var act = () => provider.GetTilesForBounds(-80, -180, 80, 180, 6);

        act.Should().Throw<ArgumentException>().WithMessage("*exceeds the maximum*");
    }

    [Fact]
    public void GetTilesForBounds_OversizedRequest_ThrowsOnEveryCall()
    {
        // A rejected request must not be cached and returned on a later call.
        using var provider = CreateProvider(maxTilesPerRequest: 10);

        var act = () => provider.GetTilesForBounds(-80, -180, 80, 180, 3);

        act.Should().Throw<ArgumentException>();
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void GetTilesForBounds_ValidRequest_ReturnsExpectedTiles()
    {
        using var provider = CreateProvider();

        // Zoom 1 whole world = 2x2 tiles.
        var tiles = provider.GetTilesForBounds(-80, -180, 80, 180, 1);

        tiles.Should().HaveCount(4);
    }
}
