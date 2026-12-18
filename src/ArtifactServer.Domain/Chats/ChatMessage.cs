namespace ArtifactServer.Domain.Chats;

public enum ChatAuthor
{
    Agent,
    Human,
}

public enum ChatMessageKind
{
    /// <summary>Text (agent: Markdown, human: plain text), optionally with attachments.</summary>
    Text,
    /// <summary>Agent question with options (<see cref="ChatMessage.Choices"/>); answered once by the human.</summary>
    Choice,
    /// <summary>Agent message with an HTML form (<see cref="ChatMessage.FormHtml"/>); answered once by the human.</summary>
    Form,
    /// <summary>Human answer to a Choice or Form message (<see cref="ChatMessage.ReplyToId"/>, <see cref="ChatMessage.Values"/>).</summary>
    Answer,
}

public sealed record ChatChoice(string Value, string Label);

public sealed class ChatMessage
{
    public const int MaxChoices = 20;
    public const int MaxChoiceValueLength = 200;
    public const int MaxChoiceLabelLength = 500;

    private ChatMessage() { }

    public Guid Id { get; private set; }
    public Guid ChatId { get; private set; }
    public int Number { get; private set; }
    public ChatAuthor Author { get; private set; }
    public ChatMessageKind Kind { get; private set; }

    /// <summary>Agent: Markdown (rendered sanitized). Human: plain text. Optional for Choice, Form and Answer.</summary>
    public string? Text { get; private set; }

    public List<ChatChoice> Choices { get; private set; } = [];
    public bool MultipleChoice { get; private set; }
    public string? FormHtml { get; private set; }
    public Guid? ReplyToId { get; private set; }

    /// <summary>Answer: field name to values (a Choice answer uses the field "choice").</summary>
    public Dictionary<string, string[]> Values { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }

    public bool IsQuestion => Kind is ChatMessageKind.Choice or ChatMessageKind.Form;

    public static ChatMessage TextMessage(Guid chatId, int number, ChatAuthor author, string? text, DateTimeOffset now) =>
        New(chatId, number, author, ChatMessageKind.Text, text, now);

    public static ChatMessage Choice(Guid chatId, int number, string? text, IEnumerable<ChatChoice> choices, bool multiple,
        DateTimeOffset now)
    {
        var m = New(chatId, number, ChatAuthor.Agent, ChatMessageKind.Choice, text, now);
        m.Choices = choices.ToList();
        m.MultipleChoice = multiple;
        return m;
    }

    public static ChatMessage Form(Guid chatId, int number, string? text, string formHtml, DateTimeOffset now)
    {
        var m = New(chatId, number, ChatAuthor.Agent, ChatMessageKind.Form, text, now);
        m.FormHtml = formHtml;
        return m;
    }

    public static ChatMessage Answer(Guid chatId, int number, Guid replyToId, IReadOnlyDictionary<string, string[]> values,
        DateTimeOffset now)
    {
        var m = New(chatId, number, ChatAuthor.Human, ChatMessageKind.Answer, null, now);
        m.ReplyToId = replyToId;
        m.Values = new Dictionary<string, string[]>(values);
        return m;
    }

    private static ChatMessage New(Guid chatId, int number, ChatAuthor author, ChatMessageKind kind, string? text,
        DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        ChatId = chatId,
        Number = number,
        Author = author,
        Kind = kind,
        Text = text,
        CreatedAt = now,
    };
}
