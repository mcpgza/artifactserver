using ArtifactServer.Application.Common;

namespace ArtifactServer.Tests;

public class EmbedOriginsTests
{
    [Theory]
    [InlineData("https://example.com", "https://example.com")]
    [InlineData("https://Example.COM/", "https://example.com")]
    [InlineData("  https://example.com  ", "https://example.com")]
    [InlineData("https://example.com:443", "https://example.com")]
    [InlineData("http://localhost:8080", "http://localhost:8080")]
    [InlineData("https://sub.example.com:8443", "https://sub.example.com:8443")]
    public void Normalize_returns_browser_origin(string input, string expected) =>
        Assert.Equal(expected, EmbedOrigins.Normalize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("example.com")]
    [InlineData("*")]
    [InlineData("null")]
    [InlineData("ftp://example.com")]
    [InlineData("https://example.com/page")]
    [InlineData("https://example.com?x=1")]
    [InlineData("https://example.com#x")]
    [InlineData("https://user@example.com")]
    public void Normalize_rejects_non_origins(string? input) => Assert.Null(EmbedOrigins.Normalize(input));

    [Fact]
    public void Parse_drops_invalid_and_duplicates()
    {
        var allowed = EmbedOrigins.Parse(["https://a.example", "https://A.example/", "nonsense", "https://b.example:8443"]);
        Assert.Equal(["https://a.example", "https://b.example:8443"], allowed);
        Assert.Equal(["nonsense"], EmbedOrigins.Invalid(["https://a.example", "nonsense"]));
    }

    [Fact]
    public void Match_accepts_only_allowed_origins()
    {
        var allowed = EmbedOrigins.Parse(["https://site.example"]);
        Assert.Equal("https://site.example", EmbedOrigins.Match("https://SITE.example", allowed));
        Assert.Null(EmbedOrigins.Match("https://evil.example", allowed));
        Assert.Null(EmbedOrigins.Match("https://site.example.evil.example", allowed));
        Assert.Null(EmbedOrigins.Match(null, allowed));
    }

    [Fact]
    public void Wildcard_allows_any_valid_origin()
    {
        var allowed = EmbedOrigins.Parse(["https://a.example", " * "]);
        Assert.Equal(["*"], allowed);
        Assert.Empty(EmbedOrigins.Invalid(["*"]));
        Assert.Equal("https://anything.example", EmbedOrigins.Match("https://Anything.example", allowed));
        Assert.Null(EmbedOrigins.Match("null", allowed));
        Assert.Null(EmbedOrigins.Match("javascript:alert(1)", allowed));
        Assert.Equal("frame-ancestors *", EmbedOrigins.FrameAncestors(allowed));
    }

    [Fact]
    public void FrameAncestors_keeps_self_and_lists_allowed()
    {
        Assert.Equal("frame-ancestors 'self'", EmbedOrigins.FrameAncestors([]));
        Assert.Equal("frame-ancestors 'self' https://a.example https://b.example",
            EmbedOrigins.FrameAncestors(["https://a.example", "https://b.example"]));
    }
}
