using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Infrastructure.Webhooks;

/// <summary>Delivers one submission to one webhook, retrying failures that are safe to retry.</summary>
public sealed class WebhookSender(
    IHttpClientFactory httpClients,
    IOptionsMonitor<ArtifactServerOptions> options,
    TimeProvider clock,
    ILogger<WebhookSender> logger)
{
    public const string HttpClientName = "webhooks";

    /// <summary>Longest wait between attempts; a longer Retry-After ends the delivery instead.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    /// <summary>Wait before attempt n+1 (n = attempts made so far): 1 s, 5 s, 25 s, ... capped at <see cref="MaxRetryDelay"/>.</summary>
    public Func<int, TimeSpan> RetryDelay { get; set; } =
        n => TimeSpan.FromSeconds(Math.Min(MaxRetryDelay.TotalSeconds, Math.Pow(5, n - 1)));

    /// <returns>True when the receiver answered 2xx.</returns>
    public async Task<bool> DeliverAsync(WebhookOptions hook, SubmissionReceived e, CancellationToken ct)
    {
        var deliveryId = Guid.CreateVersion7();
        var body = WebhookPayload.BuildFor(hook.Format, e, deliveryId, hook.IncludeData);
        var maxAttempts = Math.Max(1, options.CurrentValue.WebhookMaxAttempts);
        var client = httpClients.CreateClient(HttpClientName);

        for (var attempt = 1; ; attempt++)
        {
            string failure;
            TimeSpan? retryAfter = null;
            try
            {
                using var request = BuildRequest(hook, e, deliveryId, body);
                using var response = await client.SendAsync(request, ct);
                if (response.IsSuccessStatusCode)
                {
                    var session = hook.Format == WebhookFormat.ClaudeRoutine ? await RoutineSessionAsync(response, ct) : null;
                    logger.LogInformation("Webhook {Url} accepted submission {SubmissionId} (attempt {Attempt}){Session}.",
                        Redact(hook.Url), e.SubmissionId, attempt, session is null ? "" : $"; Claude session {session}");
                    return true;
                }

                failure = $"HTTP {(int)response.StatusCode}";
                if (!ShouldRetry(hook.Format, response.StatusCode))
                {
                    logger.LogWarning("Webhook {Url} rejected submission {SubmissionId} with {Failure}; not retried.",
                        Redact(hook.Url), e.SubmissionId, failure);
                    return false;
                }
                retryAfter = RetryAfter(response.Headers.RetryAfter);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // TaskCanceledException while our own token is not cancelled = HttpClient timeout.
                failure = ex is TaskCanceledException ? "timeout" : ex.Message;
                if (hook.Format == WebhookFormat.ClaudeRoutine)
                {
                    // The request may have reached the endpoint and started a session; a retry could start a second one.
                    logger.LogWarning("Webhook {Url} failed for submission {SubmissionId} ({Failure}); not retried, " +
                        "because a Claude routine fire may already have started a session.", Redact(hook.Url), e.SubmissionId, failure);
                    return false;
                }
            }

            if (attempt >= maxAttempts)
            {
                logger.LogWarning("Webhook {Url} failed for submission {SubmissionId} after {Attempts} attempts; last error: {Failure}.",
                    Redact(hook.Url), e.SubmissionId, attempt, failure);
                return false;
            }
            var delay = retryAfter ?? RetryDelay(attempt);
            if (delay > MaxRetryDelay)
            {
                logger.LogWarning("Webhook {Url} asked to retry submission {SubmissionId} after {Delay} ({Failure}); " +
                    "that is longer than {Max}, giving up.", Redact(hook.Url), e.SubmissionId, delay, failure, MaxRetryDelay);
                return false;
            }
            logger.LogInformation("Webhook {Url} attempt {Attempt} failed ({Failure}); retrying in {Delay}.",
                Redact(hook.Url), attempt, failure, delay);
            if (delay > TimeSpan.Zero) await Task.Delay(delay, clock, ct);
        }
    }

    private HttpRequestMessage BuildRequest(WebhookOptions hook, SubmissionReceived e, Guid deliveryId, string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, hook.Url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        var timestamp = clock.GetUtcNow().ToUnixTimeSeconds();
        request.Headers.Add(WebhookPayload.EventHeader, WebhookPayload.EventName);
        request.Headers.Add(WebhookPayload.DeliveryHeader, deliveryId.ToString());
        request.Headers.Add(WebhookPayload.TimestampHeader, timestamp.ToString());
        if (!string.IsNullOrEmpty(hook.Secret))
            request.Headers.Add(WebhookPayload.SignatureHeader, WebhookPayload.Sign(hook.Secret, timestamp, body));
        if (!string.IsNullOrEmpty(hook.BearerToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", hook.BearerToken);
        if (hook.Format == WebhookFormat.ClaudeRoutine)
        {
            request.Headers.TryAddWithoutValidation("anthropic-version", WebhookPayload.RoutineAnthropicVersion);
            request.Headers.TryAddWithoutValidation("anthropic-beta", WebhookPayload.RoutineAnthropicBeta);
        }
        foreach (var (name, value) in hook.Headers)
        {
            request.Headers.Remove(name);
            if (!request.Headers.TryAddWithoutValidation(name, value))
                logger.LogWarning("Webhook {Url}: header {Header} cannot be set on the request and is skipped.", Redact(hook.Url), name);
        }
        return request;
    }

    /// <summary>
    /// Default: network errors, timeouts, 408, 429, 5xx. Claude routine: only what its API reference says to retry
    /// (429 rate limit, 500 api_error, 503 overloaded), because every accepted call starts a new session.
    /// </summary>
    public static bool ShouldRetry(WebhookFormat format, HttpStatusCode status) => format switch
    {
        WebhookFormat.ClaudeRoutine => status is HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError
            or HttpStatusCode.ServiceUnavailable,
        _ => status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500,
    };

    private TimeSpan? RetryAfter(RetryConditionHeaderValue? header) => header switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } => date - clock.GetUtcNow() is var d && d > TimeSpan.Zero ? d : TimeSpan.Zero,
        _ => null,
    };

    /// <summary>The routine fire response carries the started session's URL; worth logging so it can be opened.</summary>
    private static async Task<string?> RoutineSessionAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("claude_code_session_url", out var url) ? url.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Webhook URLs often carry a token in the path or query; log only scheme, host and port.</summary>
    public static string Redact(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Authority}/..." : "(invalid url)";
}
