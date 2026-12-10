using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SignalRMapRealtime.Configuration;
using SignalRMapRealtime.Middleware;
using Xunit;

namespace SignalRMapRealtime.Tests;

// The rate-limit tracker is static and shared across middleware instances, so every test
// uses its own client IP to keep the windows independent.
public class RateLimitingMiddlewareTests
{
    private const string Path = "/api/vehicles";
    private static int _nextClient;

    private static IPAddress NewClientIp()
    {
        var n = Interlocked.Increment(ref _nextClient);
        return IPAddress.Parse($"100.64.{(n / 256) % 256}.{n % 256}");
    }

    private static RateLimitingMiddleware CreateMiddleware(RequestDelegate next, RateLimitingOptions options)
    {
        return new RateLimitingMiddleware(next, NullLogger<RateLimitingMiddleware>.Instance, Options.Create(options));
    }

    private static DefaultHttpContext CreateContext(IPAddress remoteIp, string? forwardedFor = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = Path;
        context.Connection.RemoteIpAddress = remoteIp;
        if (forwardedFor is not null)
        {
            context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        }

        return context;
    }

    [Fact]
    public async Task InvokeAsync_SpoofedForwardedFor_DoesNotResetLimit()
    {
        var options = new RateLimitingOptions { RequestsPerMinute = 2 };
        var nextCalls = 0;
        var middleware = CreateMiddleware(_ => { nextCalls++; return Task.CompletedTask; }, options);
        var remoteIp = NewClientIp();

        var contexts = new List<DefaultHttpContext>();
        for (var i = 0; i < 3; i++)
        {
            // A different spoofed X-Forwarded-For on every request must not create a new bucket
            var context = CreateContext(remoteIp, forwardedFor: $"203.0.113.{i + 1}");
            contexts.Add(context);
            await middleware.InvokeAsync(context);
        }

        nextCalls.Should().Be(2);
        contexts[0].Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        contexts[1].Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        contexts[2].Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
    }

    [Fact]
    public async Task InvokeAsync_RequestAboveLimit_ReturnsConfiguredStatusCode()
    {
        var options = new RateLimitingOptions { RequestsPerMinute = 3, TooManyRequestsStatusCode = 503 };
        var nextCalls = 0;
        var middleware = CreateMiddleware(_ => { nextCalls++; return Task.CompletedTask; }, options);
        var remoteIp = NewClientIp();

        for (var i = 0; i < 3; i++)
        {
            await middleware.InvokeAsync(CreateContext(remoteIp));
        }

        var rejected = CreateContext(remoteIp);
        await middleware.InvokeAsync(rejected);

        nextCalls.Should().Be(3);
        rejected.Response.StatusCode.Should().Be(503);
    }

    [Fact]
    public async Task InvokeAsync_ConcurrentRequests_NeverExceedLimit()
    {
        const int limit = 10;
        var options = new RateLimitingOptions { RequestsPerMinute = limit };
        var allowed = 0;
        var middleware = CreateMiddleware(_ => { Interlocked.Increment(ref allowed); return Task.CompletedTask; }, options);
        var remoteIp = NewClientIp();

        var tasks = Enumerable.Range(0, 50)
            .Select(_ => Task.Run(() => middleware.InvokeAsync(CreateContext(remoteIp))))
            .ToArray();
        await Task.WhenAll(tasks);

        allowed.Should().Be(limit);
    }
}
