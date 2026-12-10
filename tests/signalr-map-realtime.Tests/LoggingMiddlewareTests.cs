using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NSubstitute;
using SignalRMapRealtime.Middleware;
using Xunit;

namespace SignalRMapRealtime.Tests;

public class LoggingMiddlewareTests
{
    [Fact]
    public async Task InvokeAsync_RedactsAccessTokenInQueryString_BeforeLogging()
    {
        var logger = Substitute.For<ILogger<LoggingMiddleware>>();
        var middleware = new LoggingMiddleware(_ => Task.CompletedTask, logger);
        var context = new DefaultHttpContext();
        context.Request.Path = "/hubs/location/negotiate";
        context.Request.QueryString = new QueryString("?access_token=secret&x=1");

        await middleware.InvokeAsync(context);

        var logged = string.Join("\n", logger.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log))
            .Select(call => call.GetArguments()[2]?.ToString()));

        logged.Should().Contain("/hubs/location/negotiate?access_token=***&x=1");
        logged.Should().NotContain("secret");
    }
}
