#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Middleware;

using Microsoft.Extensions.Options;
using SignalRMapRealtime.Configuration;

/// <summary>
/// Rate limiting middleware that protects the API from abuse and DoS attacks.
/// Tracks requests per IP address and optionally per user (if authenticated).
/// Returns 429 (Too Many Requests) when limits are exceeded.
/// Uses in-memory storage for simplicity; use distributed cache for multi-instance deployments.
/// </summary>
public class RateLimitingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RateLimitingMiddleware> _logger;
    private readonly RateLimitingOptions _options;

    // In-memory store for tracking requests: Key = "ip:address" or "user:id", Value = list of request timestamps
    private static readonly Dictionary<string, List<DateTime>> RequestTracker = new();
    private static readonly object LockObject = new();
    private static int _requestCount = 0;
    private const int PruneEveryNRequests = 1000;
    private const int PruneWhenSizeExceeds = 10000;
    private const int MaxTimestampsPerClient = 1000;
    private readonly int _windowSizeSeconds;

    /// <summary>
    /// Initializes the rate limiting middleware.
    /// </summary>
    public RateLimitingMiddleware(RequestDelegate next, ILogger<RateLimitingMiddleware> logger, IOptions<RateLimitingOptions> options)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _windowSizeSeconds = _options.WindowSizeSeconds;
    }

    /// <summary>
    /// Processes each HTTP request and enforces rate limits.
    /// Checks request count within the configured time window.
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        // Skip rate limiting if disabled globally
        if (!_options.Enabled)
        {
            await _next(context);
            return;
        }

        var request = context.Request;

        // Skip rate limiting for exempted endpoints
        if (IsExemptedEndpoint(request.Path))
        {
            await _next(context);
            return;
        }

        var clientId = GetClientIdentifier(context);

        // Skip rate limiting for whitelisted IPs
        if (IsWhitelistedIp(clientId))
        {
            await _next(context);
            return;
        }

        // Get the rate limit for this endpoint
        var requestsPerMinute = GetRateLimitForEndpoint(request.Path);

        // Check and record the request atomically so concurrent requests cannot all pass the check
        if (!TryAcquire(clientId, requestsPerMinute, out var remaining))
        {
            _logger.LogWarning("Rate limit exceeded for client {ClientId}. Path: {Path}", clientId, request.Path);

            context.Response.StatusCode = _options.TooManyRequestsStatusCode;
            context.Response.ContentType = "application/json";

            // Add rate limit headers if enabled
            if (_options.IncludeRateLimitHeaders)
            {
                context.Response.Headers["X-RateLimit-Limit"] = requestsPerMinute.ToString();
                context.Response.Headers["X-RateLimit-Remaining"] = "0";
                context.Response.Headers["X-RateLimit-Reset"] = DateTime.UtcNow.AddSeconds(_options.WindowSizeSeconds).ToUnixTimestamp().ToString();
            }

            await context.Response.WriteAsJsonAsync(new
            {
                error = "Rate limit exceeded",
                retryAfterSeconds = _options.WindowSizeSeconds
            });

            return;
        }

        // Add rate limit headers to response if enabled
        if (_options.IncludeRateLimitHeaders)
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers["X-RateLimit-Limit"] = requestsPerMinute.ToString();
                context.Response.Headers["X-RateLimit-Remaining"] = remaining.ToString();
                context.Response.Headers["X-RateLimit-Reset"] = DateTime.UtcNow.AddSeconds(_options.WindowSizeSeconds).ToUnixTimestamp().ToString();
                return Task.CompletedTask;
            });
        }

        await _next(context);
    }

    /// <summary>
    /// Gets a unique identifier for the client (IP address or user ID).
    /// Prioritizes authenticated user ID over IP address.
    /// </summary>
    private string GetClientIdentifier(HttpContext context)
    {
        // If user is authenticated, use user ID for per-user rate limiting
        if (_options.EnableUserBasedLimiting && context.User?.Identity?.IsAuthenticated == true)
        {
            var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (!string.IsNullOrEmpty(userId))
                return $"user:{userId}";
        }

        // Fall back to IP-based rate limiting
        if (_options.EnableIpBasedLimiting)
        {
            var ipAddress = GetClientIpAddress(context);
            return $"ip:{ipAddress}";
        }

        return "unknown";
    }

    /// <summary>
    /// Extracts the client's IP address from the connection.
    /// X-Forwarded-For is deliberately ignored: it is client-controlled and would let callers
    /// pick their own rate-limit bucket or spoof a whitelisted IP. Behind a reverse proxy,
    /// configure ForwardedHeadersOptions (KnownProxies/KnownNetworks) so RemoteIpAddress is rewritten.
    /// </summary>
    private string GetClientIpAddress(HttpContext context)
    {
        return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    /// <summary>
    /// Determines the rate limit for a specific endpoint.
    /// Different endpoints have different limits based on their function.
    /// </summary>
    private int GetRateLimitForEndpoint(PathString path)
    {
        var pathValue = path.Value ?? string.Empty;

        return pathValue switch
        {
            var p when p.StartsWith("/api/locations", StringComparison.OrdinalIgnoreCase) => _options.LocationUpdatesPerMinute,
            var p when p.StartsWith("/api/auth", StringComparison.OrdinalIgnoreCase) => _options.AuthenticationAttemptsPerMinute,
            var p when p.Contains("/list", StringComparison.OrdinalIgnoreCase) || p.Contains("/search", StringComparison.OrdinalIgnoreCase) => _options.ListEndpointsPerMinute,
            var p when p.StartsWith("/webhooks", StringComparison.OrdinalIgnoreCase) => _options.WebhookRequestsPerMinute,
            _ => _options.RequestsPerMinute
        };
    }

    /// <summary>
    /// Atomically checks the client's limit and, if it is not exceeded, records the request.
    /// Returns false without recording when the limit is already reached.
    /// </summary>
    /// <param name="clientId">Tracker key such as "ip:10.0.0.1" or "user:42".</param>
    /// <param name="requestsPerMinute">Maximum requests allowed within the window.</param>
    /// <param name="remaining">
    /// Requests still allowed in the current window after this call: the count left after a
    /// successful record, or 0 when rejected.
    /// </param>
    private bool TryAcquire(string clientId, int requestsPerMinute, out int remaining)
    {
        lock (LockObject)
        {
            if (!RequestTracker.TryGetValue(clientId, out var timestamps))
            {
                timestamps = new List<DateTime>();
                RequestTracker[clientId] = timestamps;
            }

            var cutoffTime = DateTime.UtcNow.AddSeconds(-_windowSizeSeconds);
            var recentRequests = timestamps.Count(t => t > cutoffTime);

            if (recentRequests >= requestsPerMinute)
            {
                remaining = 0;
                return false;
            }

            timestamps.Add(DateTime.UtcNow);
            remaining = Math.Max(0, requestsPerMinute - recentRequests - 1);

            // Increment request counter and possibly prune
            _requestCount++;
            if (_requestCount >= PruneEveryNRequests || RequestTracker.Count > PruneWhenSizeExceeds)
            {
                _requestCount = 0;
                PruneOldEntries(_windowSizeSeconds);
            }

            // Clean up old requests for this client to prevent memory bloat
            if (timestamps.Count > MaxTimestampsPerClient)
            {
                timestamps.RemoveAll(t => t < cutoffTime);
            }

            return true;
        }
    }

    /// <summary>
    /// Sweeps all client entries to remove outdated timestamps and empty entries.
    /// Must be called while holding <c>LockObject</c>.
    /// </summary>
    /// <param name="windowSizeSeconds">Window length; timestamps older than this are discarded.</param>
    private static void PruneOldEntries(int windowSizeSeconds)
    {
        var cutoffTime = DateTime.UtcNow.AddSeconds(-windowSizeSeconds);
        var keysToRemove = new List<string>();

        foreach (var kvp in RequestTracker)
        {
            var timestamps = kvp.Value;
            // Remove outdated timestamps
            timestamps.RemoveAll(t => t < cutoffTime);
            // If list becomes empty, mark for removal
            if (timestamps.Count == 0)
            {
                keysToRemove.Add(kvp.Key);
            }
        }

        // Remove empty entries
        foreach (var key in keysToRemove)
        {
            RequestTracker.Remove(key);
        }
    }

    /// <summary>
    /// Checks if an endpoint is exempted from rate limiting.
    /// </summary>
    private bool IsExemptedEndpoint(PathString path)
    {
        var pathValue = path.Value ?? string.Empty;
        return _options.ExemptedEndpoints.Any(e => pathValue.StartsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Checks if an IP address is whitelisted and should bypass rate limiting.
    /// </summary>
    private bool IsWhitelistedIp(string clientId)
    {
        if (!clientId.StartsWith("ip:"))
            return false;

        var ipAddress = clientId.Substring(3);
        return _options.WhitelistedIps.Contains(ipAddress);
    }
}

/// <summary>
/// Extension methods for registering rate limiting middleware.
/// </summary>
public static class RateLimitingMiddlewareExtensions
{
    /// <summary>
    /// Adds rate limiting middleware to the pipeline.
    /// </summary>
    public static IApplicationBuilder UseRateLimiting(this IApplicationBuilder app)
    {
        return app.UseMiddleware<RateLimitingMiddleware>();
    }
}

/// <summary>
/// Unix timestamp helper extension.
/// </summary>
internal static class UnixTimestampExtensions
{
    public static long ToUnixTimestamp(this DateTime dateTime)
    {
        return (long)dateTime.ToUniversalTime()
            .Subtract(new DateTime(1970, 1, 1))
            .TotalSeconds;
    }
}
