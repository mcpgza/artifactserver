using ArtifactServer.Application.Notifications;

namespace ArtifactServer.Web.Hosting;

/// <summary>
/// Lets interactive admin pages refresh when data changes elsewhere (another admin, the REST API, an MCP client,
/// a respondent). Subscribe from OnAfterRenderAsync(firstRender), so prerendering never subscribes, and dispose in
/// Dispose. Bursts are collapsed: one refresh runs at a time, with the events that arrived meanwhile.
/// </summary>
public sealed class LiveUpdates(ChangeFeed feed, ILogger<LiveUpdates> logger)
{
    /// <summary>Delay before a refresh starts, so that the events of one operation arrive in one batch.</summary>
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);

    /// <param name="filter">Which events concern the page; runs on the publisher's thread, keep it cheap.</param>
    /// <param name="invoke">The component's InvokeAsync, so the refresh runs on its renderer.</param>
    /// <param name="refresh">Reloads and calls StateHasChanged; receives the batch of matching events.</param>
    public IDisposable Subscribe(Func<ChangeEvent, bool> filter, Func<Func<Task>, Task> invoke,
        Func<IReadOnlyList<ChangeEvent>, Task> refresh)
    {
        var subscriber = new Subscriber(filter, invoke, refresh, logger);
        subscriber.Inner = feed.Subscribe(subscriber.OnChange);
        return subscriber;
    }

    private sealed class Subscriber(Func<ChangeEvent, bool> filter, Func<Func<Task>, Task> invoke,
        Func<IReadOnlyList<ChangeEvent>, Task> refresh, ILogger logger) : IDisposable
    {
        private readonly Lock _gate = new();
        private List<ChangeEvent> _pending = [];
        private bool _running;
        private bool _disposed;

        public IDisposable? Inner { get; set; }

        public void OnChange(ChangeEvent change)
        {
            if (!filter(change)) return;
            lock (_gate)
            {
                if (_disposed) return;
                _pending.Add(change);
                if (_running) return;
                _running = true;
            }
            _ = RunAsync();
        }

        private async Task RunAsync()
        {
            while (true)
            {
                await Task.Delay(Debounce);
                List<ChangeEvent> batch;
                lock (_gate)
                {
                    if (_disposed || _pending.Count == 0) { _running = false; return; }
                    batch = _pending;
                    _pending = [];
                }
                try
                {
                    await invoke(() => refresh(batch));
                }
                catch (ObjectDisposedException)
                {
                    return; // the circuit is gone
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Live refresh of an admin page failed.");
                }
            }
        }

        public void Dispose()
        {
            lock (_gate) _disposed = true;
            Inner?.Dispose();
        }
    }
}
