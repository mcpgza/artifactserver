using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Notifications;
using ArtifactServer.Infrastructure.Webhooks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Tests;

public class WebhookTests
{
    private static readonly Guid FormId = Guid.Parse("0193f0aa-0000-7000-8000-000000000001");

    private static SubmissionReceived Sample() => new(
        FormId, "field-trip", "Field trip", Guid.Parse("0193f0aa-0000-7000-8000-000000000002"),
        new DateTimeOffset(2026, 12, 6, 13, 0, 0, TimeSpan.Zero),
        new Dictionary<string, string[]> { ["name"] = ["Test User"] },
        "http://localhost/f/field-trip", $"http://localhost/admin/forms/{FormId}");

    [Fact]
    public void Payload_omits_answers_unless_requested()
    {
        using var without = JsonDocument.Parse(WebhookPayload.Build(Sample(), Guid.NewGuid(), includeData: false));
        Assert.Equal("submission.created", without.RootElement.GetProperty("event").GetString());
        Assert.Equal("field-trip", without.RootElement.GetProperty("form").GetProperty("slug").GetString());
        Assert.False(without.RootElement.GetProperty("submission").TryGetProperty("data", out _));

        using var with = JsonDocument.Parse(WebhookPayload.Build(Sample(), Guid.NewGuid(), includeData: true));
        Assert.Equal("Test User", with.RootElement.GetProperty("submission").GetProperty("data").GetProperty("name")[0].GetString());
    }

    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "FIELD-TRIP" }, true)]
    [InlineData(new[] { "0193f0aa-0000-7000-8000-000000000001" }, true)]
    [InlineData(new[] { "other" }, false)]
    public void Forms_filter_matches_slug_or_id(string[] forms, bool expected) =>
        Assert.Equal(expected, new WebhookOptions { Forms = [.. forms] }.Matches(FormId, "field-trip"));

    [Fact]
    public async Task Sends_signed_request_that_receiver_can_verify()
    {
        var handler = new StubHandler(HttpStatusCode.OK);
        var sender = CreateSender(handler);

        Assert.True(await sender.DeliverAsync(new WebhookOptions { Url = "https://hook.test/x", Secret = "s3cret" }, Sample(), default));

        var r = Assert.Single(handler.Requests);
        Assert.Equal("submission.created", r.Headers[WebhookPayload.EventHeader]);
        var expected = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes("s3cret"), Encoding.UTF8.GetBytes($"{r.Headers[WebhookPayload.TimestampHeader]}.{r.Body}")));
        Assert.Equal(expected, r.Headers[WebhookPayload.SignatureHeader]);
    }

    [Fact]
    public async Task No_signature_header_without_secret()
    {
        var handler = new StubHandler(HttpStatusCode.OK);
        await CreateSender(handler).DeliverAsync(new WebhookOptions { Url = "https://hook.test/x" }, Sample(), default);
        Assert.False(Assert.Single(handler.Requests).Headers.ContainsKey(WebhookPayload.SignatureHeader));
    }

    [Fact]
    public async Task Retries_transient_failure_with_same_delivery_id()
    {
        var handler = new StubHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        Assert.True(await CreateSender(handler).DeliverAsync(new WebhookOptions { Url = "https://hook.test/x" }, Sample(), default));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(handler.Requests[0].Headers[WebhookPayload.DeliveryHeader], handler.Requests[1].Headers[WebhookPayload.DeliveryHeader]);
    }

    [Fact]
    public async Task Does_not_retry_client_error()
    {
        var handler = new StubHandler(HttpStatusCode.BadRequest, HttpStatusCode.OK);
        Assert.False(await CreateSender(handler).DeliverAsync(new WebhookOptions { Url = "https://hook.test/x" }, Sample(), default));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Gives_up_after_max_attempts()
    {
        var handler = new StubHandler(HttpStatusCode.InternalServerError);
        Assert.False(await CreateSender(handler, maxAttempts: 3).DeliverAsync(new WebhookOptions { Url = "https://hook.test/x" }, Sample(), default));
        Assert.Equal(3, handler.Requests.Count);
    }

    private static WebhookOptions Routine(bool includeData = true) => new()
    {
        Url = "https://api.test/v1/claude_code/routines/trig_1/fire",
        Format = WebhookFormat.ClaudeRoutine,
        BearerToken = "sk-ant-oat01-test",
        IncludeData = includeData,
    };

    [Fact]
    public async Task Routine_sends_text_body_and_anthropic_headers()
    {
        var handler = new StubHandler(HttpStatusCode.OK);
        Assert.True(await CreateSender(handler).DeliverAsync(Routine(), Sample(), default));

        var r = Assert.Single(handler.Requests);
        Assert.Equal("Bearer sk-ant-oat01-test", r.Headers["Authorization"]);
        Assert.Equal("2023-06-01", r.Headers["anthropic-version"]);
        Assert.Equal("experimental-cc-routine-2026-04-01", r.Headers["anthropic-beta"]);

        using var doc = JsonDocument.Parse(r.Body);
        var props = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(["text"], props);
        var text = doc.RootElement.GetProperty("text").GetString()!;
        Assert.StartsWith("ArtifactServer submission.created: Field trip (field-trip)", text);
        Assert.Contains("Test User", text);
    }

    [Fact]
    public async Task Configured_headers_override_format_defaults()
    {
        var handler = new StubHandler(HttpStatusCode.OK);
        var hook = Routine();
        hook.Headers["anthropic-version"] = "2026-10-21";
        await CreateSender(handler).DeliverAsync(hook, Sample(), default);
        Assert.Equal("2026-10-21", Assert.Single(handler.Requests).Headers["anthropic-version"]);
    }

    [Fact]
    public void Routine_text_drops_answers_that_exceed_the_limit()
    {
        var big = Sample() with { Data = new Dictionary<string, string[]> { ["x"] = [new string('a', 70_000)] } };
        using var doc = JsonDocument.Parse(WebhookPayload.BuildRoutineFire(big, Guid.NewGuid(), includeData: true));
        var text = doc.RootElement.GetProperty("text").GetString()!;
        Assert.True(text.Length <= WebhookPayload.RoutineTextMaxLength);
        Assert.DoesNotContain("aaaa", text);
        Assert.Contains("get_submission", text);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.BadGateway, false)]
    [InlineData(HttpStatusCode.RequestTimeout, false)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public void Routine_retries_only_documented_statuses(HttpStatusCode status, bool expected) =>
        Assert.Equal(expected, WebhookSender.ShouldRetry(WebhookFormat.ClaudeRoutine, status));

    [Fact]
    public async Task Routine_does_not_retry_network_errors()
    {
        var handler = new StubHandler(HttpStatusCode.OK) { ThrowFirst = true };
        Assert.False(await CreateSender(handler).DeliverAsync(Routine(), Sample(), default));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Default_format_retries_network_errors()
    {
        var handler = new StubHandler(HttpStatusCode.OK) { ThrowFirst = true };
        Assert.True(await CreateSender(handler).DeliverAsync(new WebhookOptions { Url = "https://hook.test/x" }, Sample(), default));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Gives_up_when_retry_after_exceeds_cap()
    {
        var handler = new StubHandler(HttpStatusCode.TooManyRequests) { RetryAfter = TimeSpan.FromMinutes(30) };
        Assert.False(await CreateSender(handler).DeliverAsync(Routine(), Sample(), default));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Redact_keeps_only_scheme_and_host()
    {
        Assert.Equal("https://hooks.slack.com/...", WebhookSender.Redact("https://hooks.slack.com/services/T0/B0/secret-token"));
        Assert.Equal("(invalid url)", WebhookSender.Redact("not a url"));
    }

    private static WebhookSender CreateSender(StubHandler handler, int maxAttempts = 4) =>
        new(new StubFactory(handler),
            new StaticOptions(new ArtifactServerOptions { WebhookMaxAttempts = maxAttempts }),
            TimeProvider.System, NullLogger<WebhookSender>.Instance)
        { RetryDelay = _ => TimeSpan.Zero };

    private sealed record Captured(Dictionary<string, string> Headers, string Body);

    /// <summary>Answers with the given status codes in order; the last one repeats.</summary>
    private sealed class StubHandler(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];
        public bool ThrowFirst { get; init; }
        public TimeSpan? RetryAfter { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            Requests.Add(new Captured(headers, await request.Content!.ReadAsStringAsync(ct)));
            if (ThrowFirst && Requests.Count == 1) throw new HttpRequestException("connection reset");
            var response = new HttpResponseMessage(statuses[Math.Min(Requests.Count - 1, statuses.Length - 1)]);
            if (RetryAfter is { } ra) response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(ra);
            return response;
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StaticOptions(ArtifactServerOptions value) : IOptionsMonitor<ArtifactServerOptions>
    {
        public ArtifactServerOptions CurrentValue => value;
        public ArtifactServerOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<ArtifactServerOptions, string?> listener) => null;
    }
}
