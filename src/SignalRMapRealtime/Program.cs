#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SignalRMapRealtime.Authentication;
using SignalRMapRealtime.BackgroundJobs;
using SignalRMapRealtime.Configuration;
using SignalRMapRealtime.Data;
using SignalRMapRealtime.Events;
using SignalRMapRealtime.Hubs;
using SignalRMapRealtime.Integration;
using SignalRMapRealtime.Middleware;
using SignalRMapRealtime.Services;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // Configuration
        var environment = builder.Environment;
        builder.Configuration
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
            .AddJsonFile($"appsettings.{environment.EnvironmentName}.json", optional: true, reloadOnChange: true);

        // Configuration options registration with automatic validation
        builder.Services.AddOptions<CachingOptions>()
            .Bind(builder.Configuration.GetSection(CachingOptions.SectionName))
            .ValidateDataAnnotations();

        builder.Services.AddOptions<RateLimitingOptions>()
            .Bind(builder.Configuration.GetSection(RateLimitingOptions.SectionName))
            .ValidateDataAnnotations();

        builder.Services.AddOptions<NotificationOptions>()
            .Bind(builder.Configuration.GetSection(NotificationOptions.SectionName))
            .ValidateDataAnnotations();

        builder.Services.AddOptions<SignalrMapRealtimeOptions>()
            .Bind(builder.Configuration.GetSection(SignalrMapRealtimeOptions.SectionName))
            .ValidateDataAnnotations();

        // Webhook configuration registration
        builder.Services.AddOptions<WebhookOptions>()
            .Bind(builder.Configuration.GetSection(WebhookOptions.SectionName))
            .ValidateDataAnnotations();

        // --------------------------------------------------------------------
        // New: bind location‑specific tunables from configuration.
        // --------------------------------------------------------------------
        builder.Services.AddLocationOptions(builder.Configuration);

        // Hotfix: Add API Key authentication for SignalR hubs and API endpoints.
        // This ensures that unauthorized requests are properly rejected with a 401,
        // preventing clients from entering a reconnection loop due to unhandled authentication failures.
        // Keys come from SignalRMapRealtime:ApiKeyAuthentication:Keys and store only SHA-256 hashes.
        builder.Services.AddApiKeyAuthentication(options =>
            options.Keys = builder.Configuration
                .GetSection($"{SignalrMapRealtimeOptions.SectionName}:ApiKeyAuthentication:Keys")
                .Get<List<ApiKeyCredential>>() ?? []);
        builder.Services.AddAuthorization();

        // Services registration
        builder.Services.AddApplicationServices(builder.Configuration);
        builder.Services.AddSignalRServices();
        builder.Services.AddSwaggerDocumentation();

        // Cache service registration
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<ICacheService, MemoryCacheService>();

        // Event bus and dispatcher registration
        builder.Services.AddEventBus();
        builder.Services.AddDomainEventDispatcher();

        // Register stale detection event handlers
        builder.Services.AddStaleDetectionEventHandlers();

        // Notification service registration
        builder.Services.AddScoped<INotificationService, InMemoryNotificationService>();

        // Webhook handler registration
        builder.Services.AddScoped<IWebhookHandler, WebhookHandler>();

        // Outbound webhook delivery (retry, circuit breaker, dead letters)
        builder.Services.AddWebhookDelivery();

        // HTTP client factory registration
        builder.Services.AddExternalHttpClients();

        // Background workers registration
        builder.Services.AddSessionCleanupWorker();

        // Controllers and routing
        builder.Services.AddControllers();
        builder.Services.AddEndpointsApiExplorer();

        // CORS configuration
        var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? new[] { "*" };
        builder.Services.AddCors(options =>
        {
            options.AddPolicy("AllowSpecificOrigins", policy =>
            {
                policy.WithOrigins(allowedOrigins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
            });
        });

        // Logging configuration
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole();
        if (environment.IsDevelopment())
        {
            builder.Logging.AddDebug();
        }

        // Build the application
        var app = builder.Build();

        // Database initialization and migrations
        using (var scope = app.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            try
            {
                app.Logger.LogInformation("Applying database migrations...");
                context.Database.Migrate();
                app.Logger.LogInformation("Database migrations completed successfully.");
            }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "Error applying migrations: {Message}", ex.Message);
            }
        }

        // Middleware configuration
        // Error handling should be first to catch all exceptions
        app.UseErrorHandling();

        // Logging middleware for request/response tracking
        app.UseMiddleware<LoggingMiddleware>();

        // Rate limiting to prevent abuse
        app.UseRateLimiting();

        // Performance monitoring
        app.UsePerformanceMonitoring();

        if (app.Environment.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
            app.UseSwagger();
            app.UseSwaggerUI(c =>
            {
                c.SwaggerEndpoint("/swagger/v1/swagger.json", "SignalR Map Realtime API v1");
                c.RoutePrefix = "swagger";
            });
        }

        app.UseHttpsRedirection();
        app.UseRouting();
        app.UseCors("AllowSpecificOrigins");

        // Authentication and authorization (placeholder for future implementation)
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapControllers();

        // SignalR hub mapping
        app.MapHub<LocationHub>("/hubs/location");
        app.MapHub<RoutePlaybackHub>("/hubs/playback");

        // Health check endpoint
        app.MapGet("/health", async () =>
        {
            using var scope = app.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var healthy = await dbContext.Database.CanConnectAsync();
            return Results.Ok(new { status = healthy ? "healthy" : "unhealthy", timestamp = DateTime.UtcNow });
        }).WithName("Health").WithOpenApi();

        // API info endpoint
        app.MapGet("/api/info", () =>
        {
            return Results.Ok(new
            {
                title = "SignalR Map Realtime API",
                version = "1.0.0",
                description = "Real-time location tracking and mapping API using SignalR and Leaflet",
                author = "Vladyslav Zaiets",
                repository = "https://github.com/vladyslavzaiets/signalr-map-realtime"
            });
        }).WithName("ApiInfo").WithOpenApi();

        var port = app.Configuration["PORT"] ?? "5000";
        app.Logger.LogInformation($"Application starting on port {port}...");

        await app.RunAsync($"http://0.0.0.0:{port}");
    }
}
