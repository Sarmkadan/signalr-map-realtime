#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Tests.Authentication;

using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using SignalRMapRealtime.Authentication;
using Xunit;

public class ApiKeyAuthenticationHandlerTests
{
    private const string PlaintextKey = "test-key-beta";

    private static ApiKeyCredential DeviceCredential => new()
    {
        Name = "device-gateway",
        Sha256 = ApiKeyVerifier.ComputeHash(PlaintextKey),
        Scopes = new List<string> { "device", "ingest" }
    };

    /// <summary>
    /// Builds the handler directly against a <see cref="DefaultHttpContext"/> and runs authentication.
    /// </summary>
    private static async Task<AuthenticateResult> AuthenticateAsync(HttpContext context, params ApiKeyCredential[] credentials)
    {
        var options = new ApiKeyAuthenticationOptions();
        foreach (var credential in credentials)
        {
            options.Keys.Add(credential);
        }

        var optionsMonitor = Substitute.For<IOptionsMonitor<ApiKeyAuthenticationOptions>>();
        optionsMonitor.Get(Arg.Any<string>()).Returns(options);

        var handler = new ApiKeyAuthenticationHandler(optionsMonitor, NullLoggerFactory.Instance, UrlEncoder.Default);
        var scheme = new AuthenticationScheme(
            ApiKeyAuthenticationOptions.DefaultScheme,
            displayName: null,
            handlerType: typeof(ApiKeyAuthenticationHandler));

        await handler.InitializeAsync(scheme, context);
        return await handler.AuthenticateAsync();
    }

    private static HttpContext ContextWithHeader(string value)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers[AuthenticationConstants.ApiKeyHeaderName] = value;
        return context;
    }

    private static HttpContext ContextWithQuery(string parameter, string value)
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString($"?{parameter}={Uri.EscapeDataString(value)}");
        return context;
    }

    [Fact]
    public async Task AuthenticateAsync_ReadsKeyFromHeader()
    {
        var result = await AuthenticateAsync(ContextWithHeader(PlaintextKey), DeviceCredential);

        result.Succeeded.Should().BeTrue();
        result.Principal!.Identity!.Name.Should().Be("device-gateway");
    }

    [Fact]
    public async Task AuthenticateAsync_ReadsKeyFromApiKeyQueryParameter()
    {
        var context = ContextWithQuery(AuthenticationConstants.ApiKeyQueryParamName, PlaintextKey);

        var result = await AuthenticateAsync(context, DeviceCredential);

        result.Succeeded.Should().BeTrue();
        result.Principal!.Identity!.Name.Should().Be("device-gateway");
    }

    [Fact]
    public async Task AuthenticateAsync_ReadsKeyFromAccessTokenQueryParameter()
    {
        var context = ContextWithQuery("access_token", PlaintextKey);

        var result = await AuthenticateAsync(context, DeviceCredential);

        result.Succeeded.Should().BeTrue();
        result.Principal!.Identity!.Name.Should().Be("device-gateway");
    }

    [Fact]
    public async Task AuthenticateAsync_FailsWhenNoKeyIsPresent()
    {
        var result = await AuthenticateAsync(new DefaultHttpContext(), DeviceCredential);

        result.Succeeded.Should().BeFalse();
        result.Failure.Should().NotBeNull();
        result.Failure!.Message.Should().StartWith("API Key not found");
    }

    [Fact]
    public async Task AuthenticateAsync_FailsWhenKeyIsUnknown()
    {
        var result = await AuthenticateAsync(ContextWithHeader("wrong-key"), DeviceCredential);

        result.Succeeded.Should().BeFalse();
        result.Failure.Should().NotBeNull();
    }

    [Fact]
    public async Task AuthenticateAsync_IssuesScopesAsRoleClaims()
    {
        var result = await AuthenticateAsync(ContextWithHeader(PlaintextKey), DeviceCredential);

        result.Succeeded.Should().BeTrue();
        var principal = result.Principal!;

        principal.FindAll(ClaimTypes.Role).Select(c => c.Value)
            .Should().BeEquivalentTo(new[] { "device", "ingest" });
        principal.IsInRole("device").Should().BeTrue();
        principal.IsInRole("ingest").Should().BeTrue();
        principal.IsInRole("admin").Should().BeFalse();
    }

    [Fact]
    public async Task AuthenticateAsync_UsesMatchedCredentialWhenSeveralAreConfigured()
    {
        var other = new ApiKeyCredential
        {
            Name = "dashboard",
            Sha256 = ApiKeyVerifier.ComputeHash("another-key"),
            Scopes = new List<string> { "viewer" }
        };

        var result = await AuthenticateAsync(ContextWithHeader(PlaintextKey), other, DeviceCredential);

        result.Succeeded.Should().BeTrue();
        result.Principal!.FindAll(ClaimTypes.Role).Select(c => c.Value)
            .Should().BeEquivalentTo(new[] { "device", "ingest" });
    }
}
