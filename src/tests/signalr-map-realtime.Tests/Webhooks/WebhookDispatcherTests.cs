#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Tests.Webhooks;

using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SignalRMapRealtime.Integration;
using Xunit;

public class WebhookDispatcherTests
{
    private const string SignatureHeader = "X-Webhook-Signature";

    [Fact]
    public async Task DispatchAsync_SuccessfulResponse_ReportsSuccessAndResetsConsecutiveFailures()
    {
        var handler = new ScriptedHandler(_ => Respond(HttpStatusCode.OK));
        var deadLetters = new InMemoryDeadLetters();
        var dispatcher = CreateDispatcher(handler, deadLetters);
        var subscription = CreateSubscription(maxRetries: 3);
        subscription.ConsecutiveFailures = 3;

        var result = await dispatcher.DispatchAsync(subscription, CreatePayload());

        result.Success.Should().BeTrue();
        result.StatusCode.Should().Be(200);
        result.RetryCount.Should().Be(0);
        result.ErrorMessage.Should().BeNull();
        handler.CallCount.Should().Be(1);
        subscription.ConsecutiveFailures.Should().Be(0);
        subscription.TotalSuccesses.Should().Be(1);
        deadLetters.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task DispatchAsync_TwoServiceUnavailableResponsesThenSuccess_SucceedsAfterTwoRetries()
    {
        var handler = new ScriptedHandler(attempt => attempt < 2
            ? Respond(HttpStatusCode.ServiceUnavailable)
            : Respond(HttpStatusCode.OK));
        var deadLetters = new InMemoryDeadLetters();
        var dispatcher = CreateDispatcher(handler, deadLetters);

        var result = await dispatcher.DispatchAsync(CreateSubscription(maxRetries: 3), CreatePayload());

        result.Success.Should().BeTrue();
        result.StatusCode.Should().Be(200);
        result.RetryCount.Should().Be(2);
        handler.CallCount.Should().Be(3);
        deadLetters.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task DispatchAsync_ClientErrorResponse_IsNotRetriedAndIsDeadLettered()
    {
        var handler = new ScriptedHandler(_ => Respond(HttpStatusCode.BadRequest, "invalid payload"));
        var deadLetters = new InMemoryDeadLetters();
        var dispatcher = CreateDispatcher(handler, deadLetters);

        var result = await dispatcher.DispatchAsync(CreateSubscription(maxRetries: 3), CreatePayload());

        result.Success.Should().BeFalse();
        result.StatusCode.Should().Be(400);
        result.RetryCount.Should().Be(0);
        handler.CallCount.Should().Be(1);
        deadLetters.Items.Should().ContainSingle();
        deadLetters.Items[0].ErrorMessage.Should().StartWith("HTTP 400");
        deadLetters.Items[0].RetryCount.Should().Be(0);
    }

    [Fact]
    public async Task DispatchAsync_TransportErrorOnEveryAttempt_ExhaustsRetriesWritesOneDeadLetter()
    {
        var handler = new ScriptedHandler(_ => throw new HttpRequestException("connection refused"));
        var deadLetters = new InMemoryDeadLetters();
        var subscription = CreateSubscription(maxRetries: 3);
        var dispatcher = CreateDispatcher(handler, deadLetters);

        var result = await dispatcher.DispatchAsync(subscription, CreatePayload());

        result.Success.Should().BeFalse();
        result.RetryCount.Should().Be(3);
        result.ErrorMessage.Should().Contain("connection refused");
        handler.CallCount.Should().Be(4);
        deadLetters.Items.Should().ContainSingle();
        deadLetters.Items[0].RetryCount.Should().Be(3);
        subscription.TotalFailures.Should().Be(1);
        subscription.ConsecutiveFailures.Should().Be(1);
    }

    [Fact]
    public async Task DispatchAsync_OpenCircuit_FailsFastWithoutHttpCall()
    {
        var handler = new ScriptedHandler(_ => throw new HttpRequestException("connection refused"));
        var deadLetters = new InMemoryDeadLetters();
        var dispatcher = CreateDispatcher(handler, deadLetters);
        // Each dispatch makes two attempts (one retry); the fourth failed attempt reaches the threshold and opens the circuit.
        var subscription = CreateSubscription(maxRetries: 1, circuitBreakerThreshold: 4);

        await dispatcher.DispatchAsync(subscription, CreatePayload());
        await dispatcher.DispatchAsync(subscription, CreatePayload());
        handler.CallCount.Should().Be(4);

        var result = await dispatcher.DispatchAsync(subscription, CreatePayload());

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("circuit breaker is open");
        handler.CallCount.Should().Be(4);
        deadLetters.Items.Should().HaveCount(3);
    }

    [Fact]
    public async Task DispatchAsync_SecretConfigured_SetsSignatureHeaderToHmacOfBody()
    {
        const string secret = "shared-secret";
        var handler = new ScriptedHandler(_ => Respond(HttpStatusCode.OK));
        var dispatcher = CreateDispatcher(handler, new InMemoryDeadLetters());

        await dispatcher.DispatchAsync(CreateSubscription(secret: secret), CreatePayload());

        var captured = handler.Requests.Should().ContainSingle().Subject;
        var expected = "sha256=" + Convert.ToHexString(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(captured.Body)))
            .ToLowerInvariant();
        captured.Signature.Should().Be(expected);
    }

    [Fact]
    public async Task DispatchAsync_NoSecret_OmitsSignatureHeader()
    {
        var handler = new ScriptedHandler(_ => Respond(HttpStatusCode.OK));
        var dispatcher = CreateDispatcher(handler, new InMemoryDeadLetters());

        await dispatcher.DispatchAsync(CreateSubscription(secret: null), CreatePayload());

        handler.Requests.Should().ContainSingle().Which.Signature.Should().BeNull();
    }

    private static WebhookDispatcher CreateDispatcher(HttpMessageHandler handler, InMemoryDeadLetters deadLetters) =>
        new(NullLogger<WebhookDispatcher>.Instance, new FakeHttpClientFactory(handler), deadLetters);

    // BaseDelaySeconds and MaxDelaySeconds are 0 so retries run without real waiting.
    // MaxRetries must be at least 1: Polly rejects a retry strategy with MaxRetryAttempts 0.
    private static WebhookSubscription CreateSubscription(
        int maxRetries = 1,
        string? secret = null,
        int circuitBreakerThreshold = 5) => new()
    {
        Name = "test-subscriber",
        Url = "https://subscriber.example.test/hook",
        Secret = secret,
        MaxRetries = maxRetries,
        BaseDelaySeconds = 0,
        MaxDelaySeconds = 0,
        TimeoutSeconds = 5,
        CircuitBreakerThreshold = circuitBreakerThreshold,
        CircuitBreakerDurationSeconds = 300
    };

    private static OutboundWebhookPayload CreatePayload() => new()
    {
        EventId = Guid.NewGuid(),
        EventType = "location.updated",
        EventName = "LocationUpdated",
        Timestamp = DateTime.UtcNow,
        Data = new { vehicleId = 1 }
    };

    private static HttpResponseMessage Respond(HttpStatusCode statusCode, string body = "") =>
        new(statusCode) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };

    private sealed record CapturedRequest(string Body, string? Signature);

    /// <summary>
    /// Handler that records every request and answers with the result of <c>respond</c>, which receives the zero-based attempt index.
    /// Throwing from <c>respond</c> simulates a transport failure.
    /// </summary>
    private sealed class ScriptedHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private readonly List<CapturedRequest> _requests = [];

        public IReadOnlyList<CapturedRequest> Requests => _requests;

        public int CallCount => _requests.Count;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);

            string? signature = null;
            if (request.Headers.TryGetValues(SignatureHeader, out var values))
            {
                signature = values.SingleOrDefault();
            }

            var attemptIndex = _requests.Count;
            _requests.Add(new CapturedRequest(body, signature));
            return respond(attemptIndex);
        }
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class InMemoryDeadLetters : IDeadLetterRepository
    {
        public List<WebhookDeadLetter> Items { get; } = [];

        public Task AddAsync(WebhookDeadLetter deadLetter)
        {
            Items.Add(deadLetter);
            return Task.CompletedTask;
        }
    }
}
