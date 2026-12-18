using System.Threading.Channels;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Notifications;
using ArtifactServer.Domain.Chats;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Application.Chats;

/// <summary>
/// Chats between an agent (API key) and a human (secret link). The agent side addresses a chat by id; the human side
/// by the link token, and a revoked link behaves as if the chat did not exist.
/// </summary>
public sealed class ChatService(
    IChatRepository chats,
    FormService formService,
    IChatMarkdownRenderer markdown,
    IPublicUrlProvider urls,
    IOptions<ArtifactServerOptions> options,
    TimeProvider clock,
    IChangeNotifier changes,
    ChangeFeed feed)
{
    public const int MaxPageSize = 500;
    public const string ChoiceField = "choice";
    private const int MaxAttempts = 8;
    private readonly ArtifactServerOptions _options = options.Value;

    // ---- Agent side ----

    public async Task<IReadOnlyList<ChatDto>> ListAsync(CancellationToken ct = default) =>
        (await chats.ListAsync(ct)).Select(ToDto).ToList();

    public async Task<ChatDto> GetAsync(Guid id, CancellationToken ct = default) =>
        ToDto(await chats.ReadAsync(id, ct) ?? throw NotFound(id));

    public async Task<ChatDto> CreateAsync(CreateChatRequest request, CancellationToken ct = default)
    {
        var title = ValidateTitle(request.Title);
        var text = string.IsNullOrWhiteSpace(request.Message) ? null : ValidateText(request.Message);

        var now = clock.GetUtcNow();
        var chat = Chat.Create(title, now);
        chats.Add(chat);
        if (text is not null)
            chats.Add(ChatMessage.TextMessage(chat.Id, chat.NextMessageNumber(now), ChatAuthor.Agent, text, now));
        await chats.SaveChangesAsync(ct);
        changes.Publish(new ChangeEvent(ChangeKind.ChatUpdated, chat.Id));
        if (text is not null) changes.Publish(new ChangeEvent(ChangeKind.ChatMessagesChanged, chat.Id));
        return ToDto(chat);
    }

    public Task<ChatDto> RenameAsync(Guid id, string? title, CancellationToken ct = default)
    {
        var t = ValidateTitle(title);
        return MutateAsync(id, (c, now) => c.Rename(t, now), ct);
    }

    public Task<ChatDto> RevokeLinkAsync(Guid id, CancellationToken ct = default) =>
        MutateAsync(id, (c, now) => c.RevokeLink(now), ct);

    public Task<ChatDto> RotateLinkAsync(Guid id, CancellationToken ct = default) =>
        MutateAsync(id, (c, now) => c.RotateLink(now), ct);

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var chat = await chats.GetByIdAsync(id, ct) ?? throw NotFound(id);
        chats.Remove(chat);
        await chats.SaveChangesAsync(ct);
        changes.Publish(new ChangeEvent(ChangeKind.ChatDeleted, id));
    }

    /// <summary>Sends an agent message: text (Markdown, optionally with files), a choice question or a form.</summary>
    public async Task<ChatMessageDto> SendAsync(Guid chatId, SendChatMessageRequest request,
        IReadOnlyList<ChatFileInput>? files = null, CancellationToken ct = default)
    {
        files ??= [];
        var text = string.IsNullOrWhiteSpace(request.Text) ? null : ValidateText(request.Text);
        var hasChoices = request.Choices is { Count: > 0 };
        var hasForm = request.FormHtml is not null || request.Form is not null;
        if (hasChoices && hasForm)
            throw ValidationException.For("message", "A message is either a choice question or a form, not both.");
        if ((hasChoices || hasForm) && files.Count > 0)
            throw ValidationException.For("files", "Files can only be attached to text messages.");
        if (request.FormHtml is not null && request.Form is not null)
            throw ValidationException.For("form", "Give either formHtml or form, not both.");

        Func<Guid, int, DateTimeOffset, ChatMessage> create;
        if (hasChoices)
        {
            if (text is null) throw ValidationException.For("text", "A choice question needs a text (the question).");
            var choices = ValidateChoices(request.Choices!);
            var multiple = request.Multiple ?? false;
            create = (id, n, now) => ChatMessage.Choice(id, n, text, choices, multiple, now);
        }
        else if (hasForm)
        {
            var html = request.FormHtml ?? (await formService.FindAsync(request.Form!, ct)).Html;
            var errors = new Dictionary<string, string[]>();
            formService.ValidateHtml(html, errors);
            if (errors.Count > 0) throw new ValidationException(errors.ToDictionary(e => e.Key == "html" ? "formHtml" : e.Key, e => e.Value));
            create = (id, n, now) => ChatMessage.Form(id, n, text, html, now);
        }
        else
        {
            if (text is null && files.Count == 0) throw ValidationException.For("text", "The message is empty.");
            create = (id, n, now) => ChatMessage.TextMessage(id, n, ChatAuthor.Agent, text, now);
        }
        ValidateFiles(files);

        var message = await AppendAsync(() => chats.GetByIdAsync(chatId, ct), chatId.ToString(), _ => Task.CompletedTask,
            create, files, ct);
        return (await ToDtosAsync([message], forPage: false, ct))[0];
    }

    /// <summary>
    /// Messages with a number above <paramref name="after"/>, optionally only one author's. When there are none yet,
    /// waits up to <paramref name="wait"/> (capped by ChatMaxWaitSeconds) for one to arrive, then returns what there is.
    /// </summary>
    public async Task<ChatMessagesDto> ListMessagesAsync(Guid chatId, int after = 0, int limit = 100, ChatAuthor? author = null,
        TimeSpan wait = default, bool forPage = false, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, MaxPageSize);
        after = Math.Max(0, after);
        var max = TimeSpan.FromSeconds(Math.Max(0, _options.ChatMaxWaitSeconds));
        if (wait > max) wait = max;

        // Subscribe before the first read, so a message committed in between still wakes the wait.
        var signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        using var subscription = wait > TimeSpan.Zero
            ? feed.Subscribe(e => { if (e.Id == chatId && e.IsChatEvent) signal.Writer.TryWrite(true); })
            : null;
        using var timeout = new CancellationTokenSource(wait > TimeSpan.Zero ? wait : Timeout.InfiniteTimeSpan);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        while (true)
        {
            var chat = await chats.ReadAsync(chatId, ct) ?? throw NotFound(chatId);
            var page = await chats.ListMessagesAsync(chatId, after, limit, ct);
            var hasMore = page.Count == limit;
            var lastNumber = page.Count > 0 ? page[^1].Number : after;
            var selected = author is { } a ? page.Where(m => m.Author == a).ToList() : page.ToList();

            if (selected.Count > 0 || wait <= TimeSpan.Zero || timeout.IsCancellationRequested || hasMore)
                return new ChatMessagesDto(chatId, await ToDtosAsync(selected, forPage, ct), lastNumber, hasMore, chat.LinkRevoked);

            // Only other authors' messages so far: move past them and keep waiting.
            after = lastNumber;
            try
            {
                await signal.Reader.WaitToReadAsync(linked.Token);
                signal.Reader.TryRead(out _);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                // Timed out: one last read below returns what arrived (normally nothing).
            }
        }
    }

    public async Task<ChatFile> GetAttachmentAsync(Guid chatId, Guid attachmentId, CancellationToken ct = default)
    {
        var a = await chats.GetAttachmentAsync(chatId, attachmentId, ct)
                ?? throw new NotFoundException($"Attachment '{attachmentId}' was not found in chat '{chatId}'.");
        return new ChatFile(a.FileName, a.ContentType, a.Content);
    }

    // ---- Human side (secret link) ----

    public async Task<PublicChatDto?> GetPublicAsync(string token, CancellationToken ct = default)
    {
        var chat = await ActiveChatAsync(token, ct);
        return chat is null ? null : new PublicChatDto(chat.Title, chat.MessageCount);
    }

    /// <summary>Id of the chat behind an active link, for the public live-update stream; null if there is none.</summary>
    public async Task<Guid?> FindPublicIdAsync(string token, CancellationToken ct = default) =>
        (await ActiveChatAsync(token, ct))?.Id;

    /// <summary>State for the public live-update stream of the chat opened with <paramref name="token"/>.</summary>
    public async Task<LiveChatStateDto> GetLiveStateAsync(Guid chatId, string token, CancellationToken ct = default)
    {
        var chat = await chats.ReadAsync(chatId, ct);
        return chat is null || chat.LinkRevoked || chat.Token != token ? LiveChatStateDto.Gone : new LiveChatStateDto(true, chat.MessageCount);
    }

    public async Task<ChatMessagesDto> ListPublicMessagesAsync(string token, int after = 0, int limit = 200, CancellationToken ct = default)
    {
        var chat = await ActiveChatAsync(token, ct) ?? throw PublicNotFound();
        return await ListMessagesAsync(chat.Id, after, limit, forPage: true, ct: ct);
    }

    public async Task<ChatMessageDto> SendHumanAsync(string token, HumanMessageRequest request,
        IReadOnlyList<ChatFileInput>? files = null, CancellationToken ct = default)
    {
        files ??= [];
        var text = string.IsNullOrWhiteSpace(request.Text) ? null : ValidateText(request.Text);
        if (text is null && files.Count == 0) throw ValidationException.For("text", "The message is empty.");
        ValidateFiles(files);

        var message = await AppendAsync(() => ActiveChatAsync(token, ct), null, _ => Task.CompletedTask,
            (id, n, now) => ChatMessage.TextMessage(id, n, ChatAuthor.Human, text, now), files, ct);
        return (await ToDtosAsync([message], forPage: true, ct))[0];
    }

    /// <summary>Answers a choice or form message once.</summary>
    public async Task<ChatMessageDto> AnswerAsync(string token, Guid questionId, ChatAnswerRequest request, CancellationToken ct = default)
    {
        var values = CleanFields(request.Fields);

        var message = await AppendAsync(() => ActiveChatAsync(token, ct), null, async chat =>
            {
                var question = await chats.GetMessageAsync(chat.Id, questionId, ct);
                if (question is null || !question.IsQuestion || question.Author != ChatAuthor.Agent)
                    throw new NotFoundException($"Question '{questionId}' was not found.");
                if ((await chats.AnsweredAsync([questionId], ct)).Count > 0)
                    throw ValidationException.For("answer", "This question has already been answered.");
                if (question.Kind == ChatMessageKind.Choice) ValidateChoiceAnswer(question, values);
            },
            (id, n, now) => ChatMessage.Answer(id, n, questionId, values, now), [], ct);
        return (await ToDtosAsync([message], forPage: true, ct))[0];
    }

    public async Task<ChatFile?> GetPublicAttachmentAsync(string token, Guid attachmentId, CancellationToken ct = default)
    {
        var chat = await ActiveChatAsync(token, ct);
        if (chat is null) return null;
        var a = await chats.GetAttachmentAsync(chat.Id, attachmentId, ct);
        return a is null ? null : new ChatFile(a.FileName, a.ContentType, a.Content);
    }

    // ---- Internals ----

    /// <summary>
    /// Numbers and saves a message (and its files). The chat's message counter is a concurrency token: when another
    /// writer took the number first, the attempt is discarded and repeated from a fresh read.
    /// </summary>
    private async Task<ChatMessage> AppendAsync(Func<Task<Chat?>> load, string? chatIdForError, Func<Chat, Task> check,
        Func<Guid, int, DateTimeOffset, ChatMessage> create, IReadOnlyList<ChatFileInput> files, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var chat = await load() ?? throw (chatIdForError is null ? PublicNotFound() : new NotFoundException($"Chat '{chatIdForError}' was not found."));
            await check(chat);
            var now = clock.GetUtcNow();
            var message = create(chat.Id, chat.NextMessageNumber(now), now);
            chats.Add(message);
            foreach (var f in files)
                chats.Add(ChatAttachment.Create(chat.Id, message.Id, CleanFileName(f.FileName), CleanContentType(f.ContentType), f.Content, now));
            try
            {
                await chats.SaveChangesAsync(ct);
                changes.Publish(new ChangeEvent(ChangeKind.ChatMessagesChanged, chat.Id));
                return message;
            }
            catch (ConcurrencyConflictException) when (attempt < MaxAttempts)
            {
                chats.DiscardChanges();
                await Task.Delay(Random.Shared.Next(5, 20 * attempt), ct);
            }
        }
    }

    private async Task<ChatDto> MutateAsync(Guid id, Action<Chat, DateTimeOffset> change, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var chat = await chats.GetByIdAsync(id, ct) ?? throw NotFound(id);
            change(chat, clock.GetUtcNow());
            try
            {
                await chats.SaveChangesAsync(ct);
                changes.Publish(new ChangeEvent(ChangeKind.ChatUpdated, id));
                return ToDto(chat);
            }
            catch (ConcurrencyConflictException) when (attempt < MaxAttempts)
            {
                chats.DiscardChanges();
            }
        }
    }

    private async Task<Chat?> ActiveChatAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token) || token.Length != Chat.TokenLength) return null;
        var chat = await chats.GetByTokenAsync(token, ct);
        return chat is null || chat.LinkRevoked ? null : chat;
    }

    private async Task<IReadOnlyList<ChatMessageDto>> ToDtosAsync(IReadOnlyList<ChatMessage> messages, bool forPage, CancellationToken ct)
    {
        if (messages.Count == 0) return [];
        var questionIds = messages.Where(m => m.IsQuestion).Select(m => m.Id).ToList();
        var answered = questionIds.Count > 0 ? await chats.AnsweredAsync(questionIds, ct) : new HashSet<Guid>();
        var attachments = (await chats.AttachmentsAsync(messages.Select(m => m.Id).ToList(), ct))
            .ToLookup(a => a.MessageId, a => new ChatAttachmentDto(a.Id, a.FileName, a.ContentType, a.Size));

        return messages.Select(m => new ChatMessageDto(
            m.Id,
            m.Number,
            m.Author == ChatAuthor.Agent ? "agent" : "human",
            m.Kind.ToString().ToLowerInvariant(),
            m.Text,
            m.Kind == ChatMessageKind.Choice ? m.Choices : null,
            m.MultipleChoice,
            m.Kind == ChatMessageKind.Form,
            m.ReplyToId,
            m.Kind == ChatMessageKind.Answer ? m.Values : null,
            m.IsQuestion ? answered.Contains(m.Id) : null,
            attachments[m.Id].ToList(),
            m.CreatedAt,
            Html: forPage && m.Author == ChatAuthor.Agent && m.Text is not null ? markdown.ToHtml(m.Text) : null,
            FormDocument: forPage && m.FormHtml is not null ? FormDocumentBuilder.Build(m.FormHtml, _options.AllowFormNetworkAccess) : null))
            .ToList();
    }

    private ChatDto ToDto(Chat c) =>
        new(c.Id, c.Title, urls.ChatUrl(c.Token), c.LinkRevoked, c.MessageCount, c.CreatedAt, c.UpdatedAt);

    private static string ValidateTitle(string? title)
    {
        var t = title?.Trim();
        if (string.IsNullOrEmpty(t)) throw ValidationException.For("title", "Title is required.");
        if (t.Length > Chat.MaxTitleLength) throw ValidationException.For("title", $"Title is longer than {Chat.MaxTitleLength} characters.");
        return t;
    }

    private string ValidateText(string text)
    {
        var t = text.Trim();
        if (t.Length > _options.MaxChatMessageLength)
            throw ValidationException.For("text", $"The text is longer than {_options.MaxChatMessageLength} characters.");
        return t;
    }

    private static List<ChatChoice> ValidateChoices(IReadOnlyList<ChatChoice> input)
    {
        if (input.Count > ChatMessage.MaxChoices)
            throw ValidationException.For("choices", $"At most {ChatMessage.MaxChoices} choices.");
        var result = new List<ChatChoice>(input.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in input)
        {
            var value = c?.Value?.Trim();
            var label = string.IsNullOrWhiteSpace(c?.Label) ? value : c.Label.Trim();
            if (string.IsNullOrEmpty(value) || value.Length > ChatMessage.MaxChoiceValueLength)
                throw ValidationException.For("choices", $"Choice values must be 1-{ChatMessage.MaxChoiceValueLength} characters.");
            if (label!.Length > ChatMessage.MaxChoiceLabelLength)
                throw ValidationException.For("choices", $"Choice labels must be at most {ChatMessage.MaxChoiceLabelLength} characters.");
            if (!seen.Add(value)) throw ValidationException.For("choices", $"Duplicate choice value '{value}'.");
            result.Add(new ChatChoice(value, label));
        }
        return result;
    }

    private static void ValidateChoiceAnswer(ChatMessage question, IReadOnlyDictionary<string, string[]> values)
    {
        if (!values.TryGetValue(ChoiceField, out var picked) || values.Count != 1)
            throw ValidationException.For("fields", $"A choice answer has exactly one field, '{ChoiceField}'.");
        var allowed = question.Choices.Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        if (picked.Length == 0 || picked.Any(p => !allowed.Contains(p)) || picked.Distinct().Count() != picked.Length)
            throw ValidationException.For("fields", "Pick one or more of the offered choices.");
        if (!question.MultipleChoice && picked.Length != 1)
            throw ValidationException.For("fields", "Pick exactly one choice.");
    }

    private Dictionary<string, string[]> CleanFields(Dictionary<string, string[]?>? fields)
    {
        if (fields is null || fields.Count == 0) throw ValidationException.For("fields", "The answer contains no fields.");
        if (fields.Count > _options.MaxSubmissionFields)
            throw ValidationException.For("fields", $"The answer contains more than {_options.MaxSubmissionFields} fields.");
        var clean = new Dictionary<string, string[]>(fields.Count);
        foreach (var (name, values) in fields)
        {
            var key = name?.Trim();
            if (string.IsNullOrEmpty(key) || key.Length > Submissions.SubmissionService.MaxFieldNameLength)
                throw ValidationException.For("fields", $"Field names must be 1-{Submissions.SubmissionService.MaxFieldNameLength} characters.");
            clean[key] = (values ?? []).Select(v => v ?? string.Empty).ToArray();
        }
        return clean;
    }

    private void ValidateFiles(IReadOnlyList<ChatFileInput> files)
    {
        if (files.Count > _options.MaxChatAttachmentsPerMessage)
            throw ValidationException.For("files", $"At most {_options.MaxChatAttachmentsPerMessage} files per message.");
        foreach (var f in files)
        {
            if (f.Content.Length == 0) throw ValidationException.For("files", $"File '{f.FileName}' is empty.");
            if (f.Content.LongLength > _options.MaxChatAttachmentBytes)
                throw ValidationException.For("files", $"File '{f.FileName}' is larger than {_options.MaxChatAttachmentBytes} bytes.");
        }
    }

    /// <summary>The name only (no directories), without control characters, at most 255 characters.</summary>
    internal static string CleanFileName(string? name)
    {
        var n = Path.GetFileName((name ?? "").Replace('\\', '/'));
        n = new string(n.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        if (n.Length == 0 || n is "." or "..") n = "file";
        return n.Length > ChatAttachment.MaxFileNameLength ? n[..ChatAttachment.MaxFileNameLength] : n;
    }

    private static string CleanContentType(string? type)
    {
        var t = type?.Trim();
        return string.IsNullOrEmpty(t) || t.Length > ChatAttachment.MaxContentTypeLength || t.Any(char.IsControl) || !t.Contains('/')
            ? "application/octet-stream"
            : t;
    }

    private static NotFoundException NotFound(Guid id) => new($"Chat '{id}' was not found.");
    private static NotFoundException PublicNotFound() => new("This chat does not exist or its link was revoked.");
}
