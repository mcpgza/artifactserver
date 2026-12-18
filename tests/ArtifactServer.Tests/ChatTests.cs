using System.Diagnostics;
using ArtifactServer.Application;
using ArtifactServer.Application.Chats;
using ArtifactServer.Application.Common;
using ArtifactServer.Domain.Chats;
using ArtifactServer.Infrastructure;
using ArtifactServer.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ArtifactServer.Tests;

/// <summary>Chats through the real services and repositories on a migrated SQLite file.</summary>
public sealed class ChatTests : IAsyncLifetime
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"artifactserver-chat-{Guid.NewGuid():N}.db");
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ArtifactServer"] = $"Data Source={_file}",
            ["ArtifactServer:DatabaseProvider"] = "Sqlite",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<ArtifactServerOptions>(o =>
        {
            o.MaxChatAttachmentBytes = 1000;
            o.MaxChatAttachmentsPerMessage = 2;
            o.ChatMaxWaitSeconds = 5;
        });
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddSingleton<IPublicUrlProvider, Urls>();
        _services = services.BuildServiceProvider();
        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().MigrateDatabaseAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _file, _file + "-wal", _file + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }

    private async Task<T> Run<T>(Func<ChatService, Task<T>> action)
    {
        await using var scope = _services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ChatService>());
    }

    private static string TokenOf(ChatDto chat) => chat.Url[(chat.Url.LastIndexOf('/') + 1)..];

    [Fact]
    public async Task Create_returns_a_secret_link_and_the_first_message()
    {
        var chat = await Run(s => s.CreateAsync(new CreateChatRequest("  Review  ", "Hello **there**")));

        Assert.Equal("Review", chat.Title);
        Assert.Equal(1, chat.MessageCount);
        Assert.StartsWith("https://test/c/", chat.Url);
        Assert.Equal(Chat.TokenLength, TokenOf(chat).Length);

        var page = await Run(s => s.ListPublicMessagesAsync(TokenOf(chat)));
        var m = Assert.Single(page.Messages);
        Assert.Equal(("agent", "text", 1), (m.Author, m.Kind, m.Number));
        Assert.Contains("<strong>there</strong>", m.Html);

        var other = await Run(s => s.CreateAsync(new CreateChatRequest("Other")));
        Assert.NotEqual(TokenOf(chat), TokenOf(other));
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.CreateAsync(new CreateChatRequest(" "))));
    }

    [Fact]
    public async Task Concurrent_messages_get_consecutive_numbers()
    {
        var chat = await Run(s => s.CreateAsync(new CreateChatRequest("Busy")));
        var token = TokenOf(chat);

        var sends = Enumerable.Range(0, 12).Select(i => i % 2 == 0
            ? Run(s => s.SendHumanAsync(token, new HumanMessageRequest($"human {i}")))
            : Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest($"agent {i}"))));
        var sent = await Task.WhenAll(sends);

        Assert.Equal(Enumerable.Range(1, 12), sent.Select(m => m.Number).Order());
        var all = await Run(s => s.ListMessagesAsync(chat.Id));
        Assert.Equal(Enumerable.Range(1, 12), all.Messages.Select(m => m.Number));
        Assert.Equal(12, all.LastNumber);
        Assert.Equal(12, (await Run(s => s.GetAsync(chat.Id))).MessageCount);
    }

    [Fact]
    public async Task Choice_questions_take_one_valid_answer()
    {
        var chat = await Run(s => s.CreateAsync(new CreateChatRequest("Pick")));
        var token = TokenOf(chat);
        var single = await Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest("Which?",
            [new ChatChoice("a", "Option A"), new ChatChoice("b", "")])));
        Assert.Equal("choice", single.Kind);
        Assert.Equal("b", single.Choices![1].Label); // empty label falls back to the value
        Assert.False(single.Answered);

        await Assert.ThrowsAsync<ValidationException>(() =>
            Run(s => s.AnswerAsync(token, single.Id, new ChatAnswerRequest(new() { ["choice"] = ["c"] }))));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Run(s => s.AnswerAsync(token, single.Id, new ChatAnswerRequest(new() { ["choice"] = ["a", "b"] }))));

        var answer = await Run(s => s.AnswerAsync(token, single.Id, new ChatAnswerRequest(new() { ["choice"] = ["b"] })));
        Assert.Equal(("human", "answer", single.Id), (answer.Author, answer.Kind, answer.ReplyToId!.Value));
        Assert.Equal(["b"], answer.Values!["choice"]);

        var again = await Assert.ThrowsAsync<ValidationException>(() =>
            Run(s => s.AnswerAsync(token, single.Id, new ChatAnswerRequest(new() { ["choice"] = ["a"] }))));
        Assert.Contains("already been answered", again.Message);

        var multi = await Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest("Which ones?",
            [new ChatChoice("x", "X"), new ChatChoice("y", "Y")], Multiple: true)));
        await Run(s => s.AnswerAsync(token, multi.Id, new ChatAnswerRequest(new() { ["choice"] = ["x", "y"] })));

        var page = await Run(s => s.ListMessagesAsync(chat.Id));
        Assert.All(page.Messages.Where(m => m.Kind == "choice"), m => Assert.True(m.Answered));

        // Only agent questions can be answered.
        var text = await Run(s => s.SendHumanAsync(token, new HumanMessageRequest("hi")));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            Run(s => s.AnswerAsync(token, text.Id, new ChatAnswerRequest(new() { ["choice"] = ["x"] }))));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest(null, [new ChatChoice("a", "A")]))));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest("dup", [new ChatChoice("a", "A"), new ChatChoice("a", "B")]))));
    }

    [Fact]
    public async Task Concurrent_answers_to_one_question_accept_exactly_one()
    {
        var chat = await Run(s => s.CreateAsync(new CreateChatRequest("Race")));
        var token = TokenOf(chat);
        var q = await Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest("Go?", [new ChatChoice("y", "Yes"), new ChatChoice("n", "No")])));

        var attempts = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            try
            {
                await Run(s => s.AnswerAsync(token, q.Id, new ChatAnswerRequest(new() { ["choice"] = [i % 2 == 0 ? "y" : "n"] })));
                return true;
            }
            catch (ValidationException) { return false; }
        }));

        Assert.Equal(1, attempts.Count(ok => ok));
        var answers = (await Run(s => s.ListMessagesAsync(chat.Id))).Messages.Where(m => m.Kind == "answer");
        Assert.Single(answers);
    }

    [Fact]
    public async Task Form_messages_carry_the_framed_document_and_accept_any_fields()
    {
        var chat = await Run(s => s.CreateAsync(new CreateChatRequest("Form")));
        var token = TokenOf(chat);
        await Assert.ThrowsAsync<ValidationException>(() =>
            Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest("x", FormHtml: "<p>no form</p>"))));

        var q = await Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest("Details please",
            FormHtml: "<form><input name=\"email\"><button>Send</button></form>")));
        Assert.True(q.HasForm);
        Assert.Null(q.FormDocument); // agent side: no page rendering

        var page = await Run(s => s.ListPublicMessagesAsync(token));
        var framed = Assert.Single(page.Messages);
        Assert.Contains("data-artifactserver-bridge", framed.FormDocument);
        Assert.Contains("connect-src 'none'", framed.FormDocument);

        var answer = await Run(s => s.AnswerAsync(token, q.Id, new ChatAnswerRequest(new() { ["email"] = ["a@b.c"], ["extra"] = null })));
        Assert.Equal(["a@b.c"], answer.Values!["email"]);
        Assert.Empty(answer.Values["extra"]);
    }

    [Fact]
    public async Task Waiting_returns_when_a_human_writes_and_skips_other_authors()
    {
        var chat = await Run(s => s.CreateAsync(new CreateChatRequest("Wait", "Question?")));
        var token = TokenOf(chat);

        var watch = Stopwatch.StartNew();
        var waiting = Run(s => s.ListMessagesAsync(chat.Id, after: 1, author: ChatAuthor.Human, wait: TimeSpan.FromSeconds(5)));
        await Task.Delay(200);
        Assert.False(waiting.IsCompleted);

        await Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest("agent follow-up"))); // number 2, filtered out
        await Task.Delay(200);
        Assert.False(waiting.IsCompleted);

        await Run(s => s.SendHumanAsync(token, new HumanMessageRequest("my answer"))); // number 3
        var result = await waiting;
        watch.Stop();

        var m = Assert.Single(result.Messages);
        Assert.Equal(("human", "my answer", 3), (m.Author, m.Text, m.Number));
        Assert.Equal(3, result.LastNumber);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Waiting_times_out_empty_and_is_capped()
    {
        var chat = await Run(s => s.CreateAsync(new CreateChatRequest("Quiet", "Anyone?")));

        var watch = Stopwatch.StartNew();
        var result = await Run(s => s.ListMessagesAsync(chat.Id, after: 1, author: ChatAuthor.Human, wait: TimeSpan.FromSeconds(1)));
        Assert.Empty(result.Messages);
        Assert.Equal(1, result.LastNumber);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.9, 4);

        // A longer wait is capped by ChatMaxWaitSeconds (5 here).
        watch.Restart();
        await Run(s => s.ListMessagesAsync(chat.Id, after: 1, author: ChatAuthor.Human, wait: TimeSpan.FromMinutes(10)));
        Assert.InRange(watch.Elapsed.TotalSeconds, 4.5, 9);
    }

    [Fact]
    public async Task Revoked_and_replaced_links_stop_working()
    {
        var chat = await Run(s => s.CreateAsync(new CreateChatRequest("Link")));
        var oldToken = TokenOf(chat);
        Assert.NotNull(await Run(s => s.GetPublicAsync(oldToken)));
        Assert.True((await Run(s => s.GetLiveStateAsync(chat.Id, oldToken))).Exists);

        var revoked = await Run(s => s.RevokeLinkAsync(chat.Id));
        Assert.True(revoked.LinkRevoked);
        Assert.Null(await Run(s => s.GetPublicAsync(oldToken)));
        Assert.False((await Run(s => s.GetLiveStateAsync(chat.Id, oldToken))).Exists);
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.SendHumanAsync(oldToken, new HumanMessageRequest("hi"))));
        // The agent side keeps working.
        await Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest("still here")));

        var rotated = await Run(s => s.RotateLinkAsync(chat.Id));
        var newToken = TokenOf(rotated);
        Assert.False(rotated.LinkRevoked);
        Assert.NotEqual(oldToken, newToken);
        Assert.Null(await Run(s => s.GetPublicAsync(oldToken)));
        Assert.NotNull(await Run(s => s.GetPublicAsync(newToken)));
        Assert.Null(await Run(s => s.GetPublicAsync("short")));
    }

    [Fact]
    public async Task Attachments_are_stored_listed_and_limited()
    {
        var chat = await Run(s => s.CreateAsync(new CreateChatRequest("Files")));
        var token = TokenOf(chat);
        var sent = await Run(s => s.SendHumanAsync(token, new HumanMessageRequest(null),
            [new ChatFileInput(@"C:\fakepath\..\notes.txt", "text/plain", "hello"u8.ToArray()),
             new ChatFileInput("../../etc/passwd", "bad\ntype", [1, 2, 3])]));

        Assert.Equal(["notes.txt", "passwd"], sent.Attachments.Select(a => a.FileName));
        Assert.Equal("application/octet-stream", sent.Attachments[1].ContentType);

        var file = await Run(s => s.GetAttachmentAsync(chat.Id, sent.Attachments[0].Id));
        Assert.Equal(("notes.txt", "text/plain", "hello"), (file.FileName, file.ContentType, System.Text.Encoding.UTF8.GetString(file.Content)));
        Assert.NotNull(await Run(s => s.GetPublicAttachmentAsync(token, sent.Attachments[1].Id)));

        var other = await Run(s => s.CreateAsync(new CreateChatRequest("Other")));
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.GetAttachmentAsync(other.Id, sent.Attachments[0].Id)));
        Assert.Null(await Run(s => s.GetPublicAttachmentAsync(TokenOf(other), sent.Attachments[0].Id)));

        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.SendHumanAsync(token, new HumanMessageRequest("big"),
            [new ChatFileInput("big.bin", null, new byte[1001])])));
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.SendHumanAsync(token, new HumanMessageRequest("many"),
            [new ChatFileInput("1", null, [1]), new ChatFileInput("2", null, [1]), new ChatFileInput("3", null, [1])])));
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.SendAsync(chat.Id,
            new SendChatMessageRequest("q", [new ChatChoice("a", "A")]), [new ChatFileInput("f", null, [1])])));
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.SendHumanAsync(token, new HumanMessageRequest("  "))));
    }

    [Fact]
    public async Task Deleting_a_chat_removes_messages_and_files()
    {
        var chat = await Run(s => s.CreateAsync(new CreateChatRequest("Gone", "first")));
        var sent = await Run(s => s.SendAsync(chat.Id, new SendChatMessageRequest("file"), [new ChatFileInput("a.txt", "text/plain", [65])]));

        await Run(async s => { await s.DeleteAsync(chat.Id); return true; });

        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.GetAsync(chat.Id)));
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(db.ChatMessages.Any(m => m.ChatId == chat.Id));
        Assert.False(db.ChatAttachments.Any(a => a.Id == sent.Attachments[0].Id));
    }

    [Theory]
    [InlineData("<script>alert(1)</script>", "&lt;script&gt;")]
    [InlineData("[x](javascript:alert(1))", "\">x</a>")]
    [InlineData("<img src=x onerror=alert(1)>", "&lt;img")]
    [InlineData("![pic](https://example.com/a.png)", "")]
    public async Task Markdown_is_rendered_without_active_content(string markdown, string expected)
    {
        await using var scope = _services.CreateAsyncScope();
        var html = scope.ServiceProvider.GetRequiredService<IChatMarkdownRenderer>().ToHtml(markdown);
        Assert.True(html.Contains(expected), html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("javascript:", html);
        Assert.DoesNotContain("<img", html); // raw HTML stays text: "&lt;img ... onerror=..." is inert
    }

    [Fact]
    public async Task Markdown_links_open_without_referrer()
    {
        await using var scope = _services.CreateAsyncScope();
        var html = scope.ServiceProvider.GetRequiredService<IChatMarkdownRenderer>()
            .ToHtml("See https://example.com and | a | b |\n|---|---|\n| 1 | 2 |\n\n- [x] done");
        Assert.Contains("href=\"https://example.com\"", html);
        Assert.Contains("rel=\"noopener noreferrer nofollow\"", html);
        Assert.Contains("target=\"_blank\"", html);
        Assert.Contains("<table>", html);
        Assert.Contains("type=\"checkbox\"", html);
    }

    private sealed class Urls : IPublicUrlProvider
    {
        public string FillUrl(string slug) => $"https://test/f/{slug}";
        public string AdminFormUrl(Guid formId) => $"https://test/admin/forms/{formId}";
        public string ChatUrl(string token) => $"https://test/c/{token}";
        public string AdminChatUrl(Guid chatId) => $"https://test/admin/chats/{chatId}";
    }
}
