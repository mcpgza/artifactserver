using System.Text.Json;
using System.Threading.Channels;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Notifications;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Web.Endpoints;

/// <summary>
/// Live updates of the public form pages (/f/{slug}, /embed/{slug}) as server-sent events; wwwroot/js/form-frame.js
/// is the client. Each "state" event carries <see cref="LiveFormStateDto"/>: sent once on connect (so a reconnecting page
/// notices what it missed) and again whenever the form, or its shared latest submission, changes.
/// </summary>
public static class LiveEndpoints
{
    public const string StateEvent = "state";
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(25);
    private static int _open;

    public static IEndpointRouteBuilder MapLiveUpdates(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/public/forms/{slug}/events", StreamAsync).AllowAnonymous();
        return app;
    }

    private static async Task StreamAsync(string slug, HttpContext ctx, FormService forms, ChangeFeed feed,
        IServiceScopeFactory scopes, IOptionsMonitor<ArtifactServerOptions> options, IHostApplicationLifetime lifetime)
    {
        var abort = ctx.RequestAborted;
        if (await forms.FindPublicIdAsync(slug, abort) is not { } formId)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var max = options.CurrentValue.LiveUpdatesMaxConnections;
        if (Interlocked.Increment(ref _open) > max)
        {
            Interlocked.Decrement(ref _open);
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            ctx.Response.Headers.RetryAfter = "60";
            return;
        }

        try
        {
            // Capacity 1 and drop: a pending signal already means "read the state again", so bursts collapse into one read.
            var signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
            using var subscription = feed.Subscribe(e =>
            {
                if (e.IsFormEvent && e.Id == formId) signals.Writer.TryWrite(true);
            });
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(abort, lifetime.ApplicationStopping);

            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache, no-transform";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            string? sent = null;
            while (!stop.IsCancellationRequested)
            {
                // A fresh scope per read: a long-lived DbContext would hand back its cached, stale entities.
                LiveFormStateDto state;
                await using (var scope = scopes.CreateAsyncScope())
                    state = await scope.ServiceProvider.GetRequiredService<FormService>().GetLiveStateAsync(formId, stop.Token);

                var json = JsonSerializer.Serialize(state, JsonSerializerOptions.Web);
                if (json != sent)
                {
                    await ctx.Response.WriteAsync($"event: {StateEvent}\ndata: {json}\n\n", stop.Token);
                    await ctx.Response.Body.FlushAsync(stop.Token);
                    sent = json;
                }
                if (!state.Exists) return;

                // Wait for a change; a comment line every 25 s keeps proxies from closing an idle stream.
                while (true)
                {
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    wait.CancelAfter(Heartbeat);
                    try
                    {
                        await signals.Reader.WaitToReadAsync(wait.Token);
                        signals.Reader.TryRead(out _);
                        break;
                    }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                    {
                        await ctx.Response.WriteAsync(": ping\n\n", stop.Token);
                        await ctx.Response.Body.FlushAsync(stop.Token);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested || lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // The page went away or the server is stopping; the browser reconnects on its own.
        }
        finally
        {
            Interlocked.Decrement(ref _open);
        }
    }
}
