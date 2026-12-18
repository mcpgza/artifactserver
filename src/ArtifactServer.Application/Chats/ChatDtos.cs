using ArtifactServer.Domain.Chats;

namespace ArtifactServer.Application.Chats;

public sealed record CreateChatRequest(string? Title, string? Message = null);

/// <summary>
/// An agent message. Exactly one shape: text (with or without files), a choice question (<see cref="Choices"/>),
/// or a form (<see cref="FormHtml"/> or the HTML of an existing form, <see cref="Form"/> = its id or slug, copied at send time).
/// </summary>
public sealed record SendChatMessageRequest(
    string? Text,
    IReadOnlyList<ChatChoice>? Choices = null,
    bool? Multiple = null,
    string? FormHtml = null,
    string? Form = null);

public sealed record HumanMessageRequest(string? Text);

/// <summary>Answer to a choice or form message, in the shape the form bridge posts: field name to values.</summary>
public sealed record ChatAnswerRequest(Dictionary<string, string[]?>? Fields);

public sealed record ChatFileInput(string FileName, string? ContentType, byte[] Content);

public sealed record ChatDto(
    Guid Id,
    string Title,
    string Url,
    bool LinkRevoked,
    int MessageCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ChatAttachmentDto(Guid Id, string FileName, string ContentType, long Size);

/// <summary>
/// One message. <see cref="Author"/>: agent | human. <see cref="Kind"/>: text | choice | form | answer.
/// <see cref="Html"/> (sanitized Markdown rendering of an agent's text) and <see cref="FormDocument"/> (the form HTML
/// prepared for the sandboxed frame) are filled only for pages that display the chat.
/// <see cref="Answered"/> is set on choice and form messages.
/// </summary>
public sealed record ChatMessageDto(
    Guid Id,
    int Number,
    string Author,
    string Kind,
    string? Text,
    IReadOnlyList<ChatChoice>? Choices,
    bool Multiple,
    bool HasForm,
    Guid? ReplyToId,
    IReadOnlyDictionary<string, string[]>? Values,
    bool? Answered,
    IReadOnlyList<ChatAttachmentDto> Attachments,
    DateTimeOffset CreatedAt,
    string? Html = null,
    string? FormDocument = null);

/// <summary>
/// A page of messages after a number. <see cref="LastNumber"/> is the number to pass as "after" next time (it also
/// covers messages filtered out by author). <see cref="HasMore"/>: the limit cut the page short.
/// </summary>
public sealed record ChatMessagesDto(
    Guid ChatId,
    IReadOnlyList<ChatMessageDto> Messages,
    int LastNumber,
    bool HasMore,
    bool LinkRevoked);

/// <summary>What the public chat page needs to start.</summary>
public sealed record PublicChatDto(string Title, int MessageCount);

/// <summary>
/// Live state of a public chat page: <see cref="LastNumber"/> changes with every new message. Exists is false once the
/// chat is deleted or this link was revoked or replaced.
/// </summary>
public sealed record LiveChatStateDto(bool Exists, int LastNumber)
{
    public static readonly LiveChatStateDto Gone = new(false, 0);
}

public sealed record ChatFile(string FileName, string ContentType, byte[] Content);

/// <summary>Attachment without its content.</summary>
public sealed record ChatAttachmentInfo(Guid Id, Guid MessageId, string FileName, string ContentType, long Size);
