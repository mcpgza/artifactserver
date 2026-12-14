using ArtifactServer.Application.Common;
using ArtifactServer.Domain.Locks;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Application.Locks;

/// <summary>Lock state without the token: safe to show to anyone who asks who holds a key.</summary>
public sealed record LockDto(string Key, string Owner, string? Note, DateTimeOffset AcquiredAt, DateTimeOffset ExpiresAt);

/// <summary>
/// Outcome of an acquire. <see cref="Token"/> is set only for the caller that got the lock; it is needed to renew
/// and release. When <see cref="Acquired"/> is false, <see cref="Lock"/> describes the current holder.
/// </summary>
public sealed record AcquireLockResult(bool Acquired, Guid? Token, LockDto Lock);

public sealed record AcquireLockRequest(string? Key, string? Owner, int? TtlSeconds, string? Note);

public sealed record RenewLockRequest(string? Key, Guid? Token, int? TtlSeconds);

public sealed record ReleaseLockRequest(string? Key, Guid? Token);

/// <summary>The caller's token does not hold the lock (released, expired and taken over, or never held).</summary>
public sealed class LockNotHeldException(string key, LockDto? current) : Exception(current is null
    ? $"Lock '{key}' is not held by this token (it was released or never acquired)."
    : $"Lock '{key}' is not held by this token; it is held by '{current.Owner}' until {current.ExpiresAt:O}.")
{
    public LockDto? Current { get; } = current;
}

public interface ILockRepository
{
    /// <summary>Atomically stores <paramref name="candidate"/> unless an unexpired lock exists for its key. Returns the stored lock or null.</summary>
    Task<ResourceLock?> TryAcquireAsync(ResourceLock candidate, DateTimeOffset now, CancellationToken ct);

    /// <summary>Sets a new expiry if <paramref name="token"/> still owns the key's row. Returns the updated lock or null.</summary>
    Task<ResourceLock?> RenewAsync(string key, Guid token, DateTimeOffset expiresAt, CancellationToken ct);

    /// <summary>Deletes the key's row if <paramref name="token"/> owns it.</summary>
    Task<bool> ReleaseAsync(string key, Guid token, CancellationToken ct);

    /// <summary>Deletes the key's row whoever owns it.</summary>
    Task<bool> ForceReleaseAsync(string key, CancellationToken ct);

    Task<ResourceLock?> GetActiveAsync(string key, DateTimeOffset now, CancellationToken ct);

    Task<IReadOnlyList<ResourceLock>> ListActiveAsync(string? keyPrefix, DateTimeOffset now, int limit, CancellationToken ct);
}

public sealed class LockService(ILockRepository locks, IOptions<ArtifactServerOptions> options, TimeProvider clock)
{
    public const int MaxListSize = 500;
    private readonly ArtifactServerOptions _options = options.Value;

    public async Task<AcquireLockResult> AcquireAsync(AcquireLockRequest request, CancellationToken ct = default)
    {
        var key = Required(request.Key, "key", ResourceLock.MaxKeyLength);
        var owner = Required(request.Owner, "owner", ResourceLock.MaxOwnerLength);
        var note = Optional(request.Note, "note", ResourceLock.MaxNoteLength);
        var ttl = Ttl(request.TtlSeconds);

        // A lock seen as held can be released between the attempt and the read; then simply try again.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var now = clock.GetUtcNow();
            var stored = await locks.TryAcquireAsync(ResourceLock.Create(key, owner, note, now, ttl), now, ct);
            if (stored is not null) return new AcquireLockResult(true, stored.Token, ToDto(stored));

            var current = await locks.GetActiveAsync(key, clock.GetUtcNow(), ct);
            if (current is not null) return new AcquireLockResult(false, null, ToDto(current));
        }
        throw new InvalidOperationException($"Lock '{key}' changed hands repeatedly during acquire.");
    }

    public async Task<LockDto> RenewAsync(RenewLockRequest request, CancellationToken ct = default)
    {
        var key = Required(request.Key, "key", ResourceLock.MaxKeyLength);
        var token = request.Token ?? throw ValidationException.For("token", "The token returned by acquire is required.");
        var renewed = await locks.RenewAsync(key, token, clock.GetUtcNow() + Ttl(request.TtlSeconds), ct);
        return renewed is not null ? ToDto(renewed) : throw await NotHeld(key, ct);
    }

    public async Task ReleaseAsync(ReleaseLockRequest request, CancellationToken ct = default)
    {
        var key = Required(request.Key, "key", ResourceLock.MaxKeyLength);
        var token = request.Token ?? throw ValidationException.For("token", "The token returned by acquire is required.");
        if (!await locks.ReleaseAsync(key, token, ct)) throw await NotHeld(key, ct);
    }

    public async Task ForceReleaseAsync(string? key, CancellationToken ct = default)
    {
        var k = Required(key, "key", ResourceLock.MaxKeyLength);
        if (!await locks.ForceReleaseAsync(k, ct)) throw new NotFoundException($"Lock '{k}' does not exist.");
    }

    /// <summary>The active lock on a key, or null when it is free.</summary>
    public async Task<LockDto?> GetAsync(string? key, CancellationToken ct = default)
    {
        var k = Required(key, "key", ResourceLock.MaxKeyLength);
        var current = await locks.GetActiveAsync(k, clock.GetUtcNow(), ct);
        return current is null ? null : ToDto(current);
    }

    public async Task<IReadOnlyList<LockDto>> ListAsync(string? keyPrefix = null, CancellationToken ct = default)
    {
        var prefix = string.IsNullOrWhiteSpace(keyPrefix) ? null : keyPrefix.Trim();
        var items = await locks.ListActiveAsync(prefix, clock.GetUtcNow(), MaxListSize, ct);
        return items.Select(ToDto).ToList();
    }

    private async Task<LockNotHeldException> NotHeld(string key, CancellationToken ct)
    {
        var current = await locks.GetActiveAsync(key, clock.GetUtcNow(), ct);
        return new LockNotHeldException(key, current is null ? null : ToDto(current));
    }

    private TimeSpan Ttl(int? seconds)
    {
        var max = Math.Max(1, _options.LockMaxTtlSeconds);
        var value = seconds ?? Math.Clamp(_options.LockDefaultTtlSeconds, 1, max);
        if (value < 1 || value > max)
            throw ValidationException.For("ttlSeconds", $"ttlSeconds must be between 1 and {max}.");
        return TimeSpan.FromSeconds(value);
    }

    private static string Required(string? value, string name, int maxLength)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v) || v.Length > maxLength)
            throw ValidationException.For(name, $"{name} must be 1-{maxLength} characters.");
        return v;
    }

    private static string? Optional(string? value, string name, int maxLength)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        if (v.Length > maxLength) throw ValidationException.For(name, $"{name} must be at most {maxLength} characters.");
        return v;
    }

    public static LockDto ToDto(ResourceLock l) => new(l.Key, l.Owner, l.Note, l.AcquiredAt, l.ExpiresAt);
}
