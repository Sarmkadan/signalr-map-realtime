#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Tests.Authentication;

using FluentAssertions;
using SignalRMapRealtime.Authentication;
using Xunit;

public class ApiKeyVerifierTests
{
    private const string KnownKey = "test-key-alpha";

    private static ApiKeyCredential Credential(string name, string sha256, params string[] scopes) => new()
    {
        Name = name,
        Sha256 = sha256,
        Scopes = scopes.ToList()
    };

    [Fact]
    public void ComputeHash_ReturnsSha256OfUtf8Key()
    {
        // SHA-256 of "abc" is a published test vector.
        ApiKeyVerifier.ComputeHash("abc")
            .Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    [Fact]
    public void ComputeHash_ReturnsSixtyFourLowercaseHexCharacters()
    {
        var hash = ApiKeyVerifier.ComputeHash(KnownKey);

        hash.Should().HaveLength(64);
        hash.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015a")]   // 63 characters
    [InlineData("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad0")] // 65 characters
    [InlineData("ga7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]  // non-hex 'g'
    [InlineData("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015a-")]  // non-hex '-'
    public void IsValidHash_RejectsNullWrongLengthAndNonHex(string? hash)
    {
        ApiKeyVerifier.IsValidHash(hash).Should().BeFalse();
    }

    [Fact]
    public void IsValidHash_AcceptsSixtyFourHexCharacters()
    {
        ApiKeyVerifier.IsValidHash(ApiKeyVerifier.ComputeHash(KnownKey)).Should().BeTrue();
        ApiKeyVerifier.IsValidHash("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD").Should().BeTrue();
    }

    [Fact]
    public void Find_ReturnsMatchingCredential()
    {
        var target = Credential("device-1", ApiKeyVerifier.ComputeHash(KnownKey), "device");
        var other = Credential("device-2", ApiKeyVerifier.ComputeHash("other-key"), "device");

        var match = ApiKeyVerifier.Find(KnownKey, new[] { other, target });

        match.Should().BeSameAs(target);
    }

    [Fact]
    public void Find_ReturnsNullForUnknownKey()
    {
        var credentials = new[]
        {
            Credential("device-1", ApiKeyVerifier.ComputeHash(KnownKey), "device")
        };

        ApiKeyVerifier.Find("wrong-key", credentials).Should().BeNull();
    }

    [Fact]
    public void Find_ReturnsNullWhenNoCredentialsConfigured()
    {
        ApiKeyVerifier.Find(KnownKey, Array.Empty<ApiKeyCredential>()).Should().BeNull();
    }

    [Fact]
    public void Find_SkipsMalformedHashWithoutThrowing()
    {
        var malformed = new[]
        {
            Credential("too-short", "abc123", "device"),
            Credential("non-hex", new string('z', 64), "device"),
            Credential("empty", string.Empty, "device"),
            Credential("valid", ApiKeyVerifier.ComputeHash(KnownKey), "ingest")
        };

        var act = () => ApiKeyVerifier.Find(KnownKey, malformed);

        act.Should().NotThrow();
        act().Should().BeSameAs(malformed[3]);
    }

    [Fact]
    public void Find_ReturnsNullWhenOnlyMalformedHashesConfigured()
    {
        var credentials = new[]
        {
            Credential("too-short", "abc123", "device")
        };

        ApiKeyVerifier.Find(KnownKey, credentials).Should().BeNull();
    }

    [Fact]
    public void Find_ReturnsFirstMatchWhenTwoCredentialsShareHash()
    {
        var hash = ApiKeyVerifier.ComputeHash(KnownKey);
        var first = Credential("first", hash, "device");
        var second = Credential("second", hash, "ingest");

        ApiKeyVerifier.Find(KnownKey, new[] { first, second }).Should().BeSameAs(first);
        ApiKeyVerifier.Find(KnownKey, new[] { second, first }).Should().BeSameAs(second);
    }
}
