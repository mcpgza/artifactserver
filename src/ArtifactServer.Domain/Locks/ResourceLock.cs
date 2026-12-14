namespace ArtifactServer.Domain.Locks;

/// <summary>
/// A lease on a named resource. Agents working in parallel acquire the lock for a key before working on the
/// resource; the holder proves ownership with <see cref="Token"/>. An expired lease counts as free.
/// </summary>
public sealed class ResourceLock
{
    public const int MaxKeyLength = 200;
    public const int MaxOwnerLength = 200;
    public const int MaxNoteLength = 1000;

    private ResourceLock() { }

    public string Key { get; private set; } = default!;
    public string Owner { get; private set; } = default!;
    public Guid Token { get; private set; }
    public string? Note { get; private set; }
    public DateTimeOffset AcquiredAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }

    public bool IsActive(DateTimeOffset now) => ExpiresAt > now;

    public static ResourceLock Create(string key, string owner, string? note, DateTimeOffset now, TimeSpan ttl) => new()
    {
        Key = key,
        Owner = owner,
        Token = Guid.NewGuid(),
        Note = note,
        AcquiredAt = now,
        ExpiresAt = now + ttl,
    };
}
