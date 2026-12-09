#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Integration;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SignalRMapRealtime.Events;

/// <summary>
/// Extension methods for registering outbound webhook delivery services.
/// </summary>
public static class WebhookDeliveryExtensions
{
    /// <summary>
    /// Registers outbound webhook delivery: subscriptions, the dispatcher with per-endpoint retry and circuit breaking,
    /// the dead-letter repository, the background delivery queue, and the event handler that feeds the queue.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="services"/> is null.</exception>
    public static IServiceCollection AddWebhookDelivery(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IWebhookSubscriptionRepository, InMemoryWebhookSubscriptionRepository>();
        services.AddSingleton<IDeadLetterRepository, InMemoryDeadLetterRepository>();
        services.AddSingleton<IWebhookDispatcher, WebhookDispatcher>();

        services.AddSingleton<WebhookDeliveryQueue>();
        services.AddSingleton<IWebhookDeliveryQueue>(sp => sp.GetRequiredService<WebhookDeliveryQueue>());
        services.AddHostedService(sp => sp.GetRequiredService<WebhookDeliveryQueue>());

        // The handler only enqueues, and all its dependencies are singletons, so it is registered as a singleton
        // to be resolvable from any scope or from the root provider.
        services.AddSingleton<WebhookEventHandler>();
        services.AddSingleton<IEventHandler<VehicleStaleEvent>>(sp => sp.GetRequiredService<WebhookEventHandler>());
        services.AddSingleton<IEventHandler<VehicleActiveEvent>>(sp => sp.GetRequiredService<WebhookEventHandler>());
        services.AddSingleton<IEventHandler<GeofenceDwellEvent>>(sp => sp.GetRequiredService<WebhookEventHandler>());

        return services;
    }
}
