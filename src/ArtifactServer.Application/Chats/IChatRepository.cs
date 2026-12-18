using ArtifactServer.Domain.Chats;

namespace ArtifactServer.Application.Chats;

public interface IChatRepository
{
    /// <summary>Tracked, for changes.</summary>
    Task<Chat?> GetByIdAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked, for changes. Revoked links are returned too; the caller decides.</summary>
    Task<Chat?> GetByTokenAsync(string token, CancellationToken ct);

    /// <summary>Untracked current state, safe to call repeatedly within one scope.</summary>
    Task<Chat?> ReadAsync(Guid id, CancellationToken ct);

    Task<IReadOnlyList<Chat>> ListAsync(CancellationToken ct);

    Task<ChatMessage?> GetMessageAsync(Guid chatId, Guid messageId, CancellationToken ct);

    /// <summary>Messages with a number above <paramref name="after"/>, ascending, untracked.</summary>
    Task<IReadOnlyList<ChatMessage>> ListMessagesAsync(Guid chatId, int after, int limit, CancellationToken ct);

    /// <summary>Which of these question ids already have an answer.</summary>
    Task<IReadOnlySet<Guid>> AnsweredAsync(IReadOnlyCollection<Guid> questionIds, CancellationToken ct);

    Task<IReadOnlyList<ChatAttachmentInfo>> AttachmentsAsync(IReadOnlyCollection<Guid> messageIds, CancellationToken ct);

    Task<ChatAttachment?> GetAttachmentAsync(Guid chatId, Guid attachmentId, CancellationToken ct);

    void Add(Chat chat);
    void Add(ChatMessage message);
    void Add(ChatAttachment attachment);
    void Remove(Chat chat);

    /// <summary>Throws <see cref="Common.ConcurrencyConflictException"/> when another writer numbered a message first.</summary>
    Task SaveChangesAsync(CancellationToken ct);

    /// <summary>Discards pending, unsaved changes, so a retry starts from a fresh read.</summary>
    void DiscardChanges();
}

/// <summary>Markdown of agent messages to HTML that is safe to insert into the chat page.</summary>
public interface IChatMarkdownRenderer
{
    string ToHtml(string markdown);
}
