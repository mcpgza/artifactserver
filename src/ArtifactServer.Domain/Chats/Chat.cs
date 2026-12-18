using System.Security.Cryptography;

namespace ArtifactServer.Domain.Chats;

/// <summary>
/// A conversation between an agent (API key: REST, MCP, CLI) and a human, who joins through a secret link
/// (/c/{token}, no login). Messages are numbered per chat (1, 2, ...); <see cref="MessageCount"/> is the last number
/// and the concurrency token that keeps the numbering gap-free when several messages arrive at once.
/// </summary>
public sealed class Chat
{
    public const int MaxTitleLength = 200;
    public const int TokenLength = 43; // 32 random bytes, base64url without padding

    private Chat() { }

    public Guid Id { get; private set; }
    public string Title { get; private set; } = default!;

    /// <summary>
    /// Secret of the human's link. Stored in plain text, so the admin page and get_chat can show the link again; it
    /// guards nothing that is not in the same database. Replaced by <see cref="RotateLink"/>.
    /// </summary>
    public string Token { get; private set; } = default!;

    /// <summary>When set, the link no longer opens the chat; the agent side keeps working and can rotate a new link.</summary>
    public bool LinkRevoked { get; private set; }

    public int MessageCount { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static Chat Create(string title, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        Title = title,
        Token = NewToken(),
        CreatedAt = now,
        UpdatedAt = now,
    };

    public void Rename(string title, DateTimeOffset now) { Title = title; UpdatedAt = now; }

    public void RevokeLink(DateTimeOffset now) { LinkRevoked = true; UpdatedAt = now; }

    /// <summary>New secret link; the old one stops working. Also re-enables a revoked link.</summary>
    public void RotateLink(DateTimeOffset now)
    {
        Token = NewToken();
        LinkRevoked = false;
        UpdatedAt = now;
    }

    /// <summary>Takes the next message number. The caller saves the message in the same unit of work.</summary>
    public int NextMessageNumber(DateTimeOffset now)
    {
        MessageCount++;
        UpdatedAt = now;
        return MessageCount;
    }

    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
