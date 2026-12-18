namespace ArtifactServer.Domain.Chats;

/// <summary>A file sent with a chat message. The content is stored in the database (size limited by configuration).</summary>
public sealed class ChatAttachment
{
    public const int MaxFileNameLength = 255;
    public const int MaxContentTypeLength = 200;

    private ChatAttachment() { }

    public Guid Id { get; private set; }
    public Guid ChatId { get; private set; }
    public Guid MessageId { get; private set; }
    public string FileName { get; private set; } = default!;
    public string ContentType { get; private set; } = default!;
    public long Size { get; private set; }
    public byte[] Content { get; private set; } = [];
    public DateTimeOffset CreatedAt { get; private set; }

    public static ChatAttachment Create(Guid chatId, Guid messageId, string fileName, string contentType, byte[] content,
        DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        ChatId = chatId,
        MessageId = messageId,
        FileName = fileName,
        ContentType = contentType,
        Size = content.LongLength,
        Content = content,
        CreatedAt = now,
    };
}
