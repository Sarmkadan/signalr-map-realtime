#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Integration;

using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering the named HTTP clients used for external services.
/// Clients are created through Microsoft's IHttpClientFactory, which manages handler lifetimes.
/// Retry and circuit-breaker behaviour for outbound webhooks lives in <see cref="WebhookDispatcher"/>,
/// because breakers must be scoped per endpoint rather than per named client.
/// </summary>
public static class HttpClientFactoryExtensions
{
    /// <summary>
    /// Upper bound for a single webhook HTTP exchange. Per-subscription <c>TimeoutSeconds</c> (max 120)
    /// is enforced per attempt by the dispatcher; this is the HttpClient-level safety net.
    /// </summary>
    private static readonly TimeSpan WebhookClientTimeout = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Registers the named HTTP clients for external services, including the webhook delivery client.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="services"/> is null.</exception>
    public static IServiceCollection AddExternalHttpClients(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddHttpClient("GoogleMaps", client =>
        {
            client.BaseAddress = new Uri("https://maps.googleapis.com/");
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.Add("Accept", "application/json");
            client.DefaultRequestHeaders.Add("User-Agent", "SignalRMapRealtime/1.0");
        })
        .SetHandlerLifetime(TimeSpan.FromMinutes(5));

        services.AddHttpClient("OpenStreetMap", client =>
        {
            client.BaseAddress = new Uri("https://nominatim.openstreetmap.org/");
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.Add("Accept", "application/json");
            client.DefaultRequestHeaders.Add("User-Agent", "SignalRMapRealtime/1.0 (+https://sarmkadan.com)");
        })
        .SetHandlerLifetime(TimeSpan.FromMinutes(5));

        // Outbound webhook delivery. Absolute subscription URLs are used per request, so no BaseAddress.
        // Content-Type is set on each request's content, never as a default request header.
        services.AddHttpClient(WebhookDispatcher.HttpClientName, client =>
        {
            client.Timeout = WebhookClientTimeout;
            client.DefaultRequestHeaders.Add("User-Agent", "SignalRMapRealtime/1.0");
        })
        .SetHandlerLifetime(TimeSpan.FromMinutes(5));

        services.AddHttpClient("NotificationService", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.Add("Accept", "application/json");
            client.DefaultRequestHeaders.Add("User-Agent", "SignalRMapRealtime/1.0");
        })
        .SetHandlerLifetime(TimeSpan.FromMinutes(5));

        return services;
    }
}
