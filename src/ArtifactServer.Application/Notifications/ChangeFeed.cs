namespace ArtifactServer.Application.Notifications;

public enum ChangeKind
{
    /// <summary>A form was created or its definition changed (HTML, title, slug, open state, sharing, template link).</summary>
    FormUpdated,
    FormDeleted,
    /// <summary>A submission of the form was added or deleted (<see cref="ChangeEvent.Id"/> is the form id).</summary>
    SubmissionsChanged,
    /// <summary>A template was created, got a new version or metadata, or its instance list changed.</summary>
    TemplateUpdated,
    TemplateDeleted,
    /// <summary>A chat was created or its title or link changed.</summary>
    ChatUpdated,
    ChatDeleted,
    /// <summary>A message was added to the chat (<see cref="ChangeEvent.Id"/> is the chat id).</summary>
    ChatMessagesChanged,
}

/// <summary>A committed change. <see cref="Id"/> is the form, template or chat id, depending on <see cref="Kind"/>.</summary>
public sealed record ChangeEvent(ChangeKind Kind, Guid Id)
{
    public bool IsFormEvent => Kind is ChangeKind.FormUpdated or ChangeKind.FormDeleted or ChangeKind.SubmissionsChanged;
    public bool IsTemplateEvent => Kind is ChangeKind.TemplateUpdated or ChangeKind.TemplateDeleted;
    public bool IsChatEvent => Kind is ChangeKind.ChatUpdated or ChangeKind.ChatDeleted or ChangeKind.ChatMessagesChanged;
}

/// <summary>Announces committed changes so open views can refresh. Called after SaveChanges; must not block or throw.</summary>
public interface IChangeNotifier
{
    void Publish(ChangeEvent change);
}

/// <summary>
/// In-process change feed (singleton): every service publishes here, and the admin circuits and the public live-update
/// stream subscribe. It only reaches subscribers in the same process, so it covers a single application instance.
/// </summary>
public sealed class ChangeFeed : IChangeNotifier
{
    private readonly Lock _gate = new();
    private Action<ChangeEvent>[] _handlers = [];

    public int SubscriberCount => Volatile.Read(ref _handlers).Length;

    public void Publish(ChangeEvent change)
    {
        foreach (var handler in Volatile.Read(ref _handlers))
        {
            // A failing subscriber must not affect the caller (the change is already committed) or the other subscribers.
            try { handler(change); }
            catch { /* subscribers handle their own errors; nothing useful can be done here */ }
        }
    }

    /// <summary>Registers a handler until the returned object is disposed. Handlers run on the publisher's thread: hand work off, don't block.</summary>
    public IDisposable Subscribe(Action<ChangeEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate) _handlers = [.. _handlers, handler];
        return new Subscription(this, handler);
    }

    private void Unsubscribe(Action<ChangeEvent> handler)
    {
        lock (_gate)
        {
            var i = Array.IndexOf(_handlers, handler);
            if (i < 0) return;
            _handlers = [.. _handlers[..i], .. _handlers[(i + 1)..]];
        }
    }

    private sealed class Subscription(ChangeFeed feed, Action<ChangeEvent> handler) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) feed.Unsubscribe(handler);
        }
    }
}
