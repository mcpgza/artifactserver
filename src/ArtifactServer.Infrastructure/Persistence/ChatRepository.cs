using ArtifactServer.Application.Chats;
using ArtifactServer.Application.Common;
using ArtifactServer.Domain.Chats;
using Microsoft.EntityFrameworkCore;

namespace ArtifactServer.Infrastructure.Persistence;

internal sealed class ChatRepository(AppDbContext db) : IChatRepository
{
    public Task<Chat?> GetByIdAsync(Guid id, CancellationToken ct) => db.Chats.FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<Chat?> GetByTokenAsync(string token, CancellationToken ct) => db.Chats.FirstOrDefaultAsync(c => c.Token == token, ct);

    public Task<Chat?> ReadAsync(Guid id, CancellationToken ct) => db.Chats.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<IReadOnlyList<Chat>> ListAsync(CancellationToken ct) =>
        await db.Chats.AsNoTracking().OrderByDescending(c => c.UpdatedAt).ThenByDescending(c => c.Id).ToListAsync(ct);

    public Task<ChatMessage?> GetMessageAsync(Guid chatId, Guid messageId, CancellationToken ct) =>
        db.ChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.ChatId == chatId && m.Id == messageId, ct);

    public async Task<IReadOnlyList<ChatMessage>> ListMessagesAsync(Guid chatId, int after, int limit, CancellationToken ct) =>
        await db.ChatMessages.AsNoTracking().Where(m => m.ChatId == chatId && m.Number > after)
            .OrderBy(m => m.Number).Take(limit).ToListAsync(ct);

    public async Task<IReadOnlySet<Guid>> AnsweredAsync(IReadOnlyCollection<Guid> questionIds, CancellationToken ct)
    {
        var ids = questionIds.ToList();
        var answered = await db.ChatMessages.AsNoTracking()
            .Where(m => m.ReplyToId != null && ids.Contains(m.ReplyToId.Value))
            .Select(m => m.ReplyToId!.Value).ToListAsync(ct);
        return answered.ToHashSet();
    }

    public async Task<IReadOnlyList<ChatAttachmentInfo>> AttachmentsAsync(IReadOnlyCollection<Guid> messageIds, CancellationToken ct)
    {
        var ids = messageIds.ToList();
        // Projection: the content stays in the database.
        return await db.ChatAttachments.AsNoTracking().Where(a => ids.Contains(a.MessageId))
            .OrderBy(a => a.Id)
            .Select(a => new ChatAttachmentInfo(a.Id, a.MessageId, a.FileName, a.ContentType, a.Size))
            .ToListAsync(ct);
    }

    public Task<ChatAttachment?> GetAttachmentAsync(Guid chatId, Guid attachmentId, CancellationToken ct) =>
        db.ChatAttachments.AsNoTracking().FirstOrDefaultAsync(a => a.ChatId == chatId && a.Id == attachmentId, ct);

    public void Add(Chat chat) => db.Chats.Add(chat);
    public void Add(ChatMessage message) => db.ChatMessages.Add(message);
    public void Add(ChatAttachment attachment) => db.ChatAttachments.Add(attachment);
    public void Remove(Chat chat) => db.Chats.Remove(chat);

    public async Task SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw new ConcurrencyConflictException(e);
        }
        catch (DbUpdateException e) when (db.ChangeTracker.Entries<ChatMessage>().Any(x => x.State == EntityState.Added))
        {
            // A new message can also lose on the unique indexes (chat_id, number) and (reply_to_id), depending on the
            // order in which the provider runs the statements; either way the service retries from a fresh read.
            throw new ConcurrencyConflictException(e);
        }
    }

    public void DiscardChanges() => db.ChangeTracker.Clear();
}
