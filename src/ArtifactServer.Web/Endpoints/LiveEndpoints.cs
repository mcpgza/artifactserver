using System.Text.Json;
using System.Threading.Channels;
using ArtifactServer.Application.Chats;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Notifications;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Web.Endpoints;

/// <summary>
/// Live updates of public pages as server-sent events. Each "state" event carries the page's current state: sent once
/// on connect (so a reconnecting page notices what it missed) and again whenever it changes. The stream ends after a
/// state that says the item no longer exists.
/// <list type="bullet">
/// <item>/api/public/forms/{slug}/events: <see cref="LiveFormStateDto"/> for /f/{slug} and /embed/{slug}
/// (client: wwwroot/js/form-frame.js).</item>
/// <item>/api/public/chats/{token}/events: <see cref="LiveChatStateDto"/> for /c/{token} (client: wwwroot/js/chat.js).</item>
/// </list>
/// Both share the LiveUpdatesMaxConnections limit.
/// </summary>
public static class LiveEndpoints
{
    public const string StateEvent = "state";
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(25);
    private static int _open;

    public static IEndpointRouteBuilder MapLiveUpdates(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/public/forms/{slug}/events", FormStreamAsync).AllowAnonymous();
        app.MapGet("/api/public/chats/{token}/events", ChatStreamAsync).AllowAnonymous();
        return app;
    }

    private static async Task FormStreamAsync(string slug, HttpContext ctx, FormService forms, ChangeFeed feed,
        IServiceScopeFactory scopes, IOptionsMonitor<ArtifactServerOptions> options, IHostApplicationLifetime lifetime)
    {
        if (await forms.FindPublicIdAsync(slug, ctx.RequestAborted) is not { } formId)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await StreamAsync(ctx, feed, scopes, options, lifetime, e => e.IsFormEvent && e.Id == formId,
            async (sp, ct) =>
            {
                var state = await sp.GetRequiredService<FormService>().GetLiveStateAsync(formId, ct);
                return (state, state.Exists);
            });
    }

    private static async Task ChatStreamAsync(string token, HttpContext ctx, ChatService chats, ChangeFeed feed,
        IServiceScopeFactory scopes, IOptionsMonitor<ArtifactServerOptions> options, IHostApplicationLifetime lifetime)
    {
        if (await chats.FindPublicIdAsync(token, ctx.RequestAborted) is not { } chatId)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await StreamAsync(ctx, feed, scopes, options, lifetime, e => e.IsChatEvent && e.Id == chatId,
            async (sp, ct) =>
            {
                var state = await sp.GetRequiredService<ChatService>().GetLiveStateAsync(chatId, token, ct);
                return (state, state.Exists);
            });
    }

    /// <summary>The SSE loop: read the state, send it when it differs from the last one sent, wait for a matching change.</summary>
    private static async Task StreamAsync<T>(HttpContext ctx, ChangeFeed feed, IServiceScopeFactory scopes,
        IOptionsMonitor<ArtifactServerOptions> options, IHostApplicationLifetime lifetime, Func<ChangeEvent, bool> filter,
        Func<IServiceProvider, CancellationToken, Task<(T State, bool Exists)>> read)
    {
        var abort = ctx.RequestAborted;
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
                if (filter(e)) signals.Writer.TryWrite(true);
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
                (T State, bool Exists) current;
                await using (var scope = scopes.CreateAsyncScope())
                    current = await read(scope.ServiceProvider, stop.Token);

                var json = JsonSerializer.Serialize(current.State, JsonSerializerOptions.Web);
                if (json != sent)
                {
                    await ctx.Response.WriteAsync($"event: {StateEvent}\ndata: {json}\n\n", stop.Token);
                    await ctx.Response.Body.FlushAsync(stop.Token);
                    sent = json;
                }
                if (!current.Exists) return;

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
