using System.Threading.Channels;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Notifications;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Infrastructure.Webhooks;

/// <summary>
/// In-memory queue between the submit request and webhook delivery. Notifications still queued or being
/// retried when the process stops are lost; the submissions themselves are already stored.
/// </summary>
public sealed class WebhookQueue(ILogger<WebhookQueue> logger) : ISubmissionNotifier
{
    public const int Capacity = 1000;

    private readonly Channel<SubmissionReceived> _channel = Channel.CreateBounded<SubmissionReceived>(
        new BoundedChannelOptions(Capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public ChannelReader<SubmissionReceived> Reader => _channel.Reader;

    public void Notify(SubmissionReceived submission)
    {
        // TryWrite never blocks; with FullMode.Wait it returns false when the queue is full.
        if (!_channel.Writer.TryWrite(submission))
            logger.LogWarning("Webhook queue is full ({Capacity}); notification for submission {SubmissionId} dropped.",
                Capacity, submission.SubmissionId);
    }
}

public sealed class WebhookDispatcher(
    WebhookQueue queue,
    WebhookSender sender,
    IOptionsMonitor<ArtifactServerOptions> options,
    ILogger<WebhookDispatcher> logger) : BackgroundService
{
    /// <summary>Deliveries in flight at once, so one slow, retrying receiver does not hold up the others.</summary>
    public const int MaxConcurrentDeliveries = 8;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogConfiguration();
        using var slots = new SemaphoreSlim(MaxConcurrentDeliveries);
        var running = new List<Task>();

        try
        {
            await foreach (var e in queue.Reader.ReadAllAsync(stoppingToken))
            {
                foreach (var hook in options.CurrentValue.Webhooks)
                {
                    if (!IsValidUrl(hook.Url) || !hook.Matches(e.FormId, e.FormSlug)) continue;
                    await slots.WaitAsync(stoppingToken);
                    running.RemoveAll(t => t.IsCompleted);
                    running.Add(Task.Run(async () =>
                    {
                        try { await sender.DeliverAsync(hook, e, stoppingToken); }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
                        catch (Exception ex) { logger.LogError(ex, "Webhook delivery crashed for submission {SubmissionId}.", e.SubmissionId); }
                        finally { slots.Release(); }
                    }, CancellationToken.None));
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }

        await Task.WhenAll(running);
    }

    private void LogConfiguration()
    {
        foreach (var hook in options.CurrentValue.Webhooks)
        {
            if (!IsValidUrl(hook.Url))
                logger.LogWarning("Webhook URL {Url} is not an absolute http(s) URL; it is ignored.", WebhookSender.Redact(hook.Url));
            else
            {
                logger.LogInformation("Webhook {Url} enabled (format: {Format}, forms: {Forms}, includeData: {IncludeData}, signed: {Signed}).",
                    WebhookSender.Redact(hook.Url), hook.Format, hook.Forms.Count == 0 ? "all" : string.Join(", ", hook.Forms),
                    hook.IncludeData, !string.IsNullOrEmpty(hook.Secret));
                if (hook.Format == WebhookFormat.ClaudeRoutine && string.IsNullOrEmpty(hook.BearerToken) && !hook.Headers.ContainsKey("Authorization"))
                    logger.LogWarning("Webhook {Url} uses the ClaudeRoutine format without BearerToken; the routine endpoint will answer 401.",
                        WebhookSender.Redact(hook.Url));
            }
        }
    }

    public static bool IsValidUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);
}
