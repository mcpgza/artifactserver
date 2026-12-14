using ArtifactServer.Application.Locks;
using ArtifactServer.Domain.Locks;
using Microsoft.EntityFrameworkCore;

namespace ArtifactServer.Infrastructure.Persistence;

/// <summary>
/// Each operation is one SQL statement, so concurrent agents are serialized by PostgreSQL's row lock on the key:
/// INSERT ... ON CONFLICT DO UPDATE ... WHERE takes over a row only if its lease has expired, and returns nothing
/// when another holder's lease is still running.
/// </summary>
internal sealed class LockRepository(AppDbContext db) : ILockRepository
{
    public async Task<ResourceLock?> TryAcquireAsync(ResourceLock c, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.ResourceLocks.FromSql($"""
            INSERT INTO resource_locks (key, owner, token, note, acquired_at, expires_at)
            VALUES ({c.Key}, {c.Owner}, {c.Token}, {c.Note}, {c.AcquiredAt}, {c.ExpiresAt})
            ON CONFLICT (key) DO UPDATE SET
                owner = EXCLUDED.owner, token = EXCLUDED.token, note = EXCLUDED.note,
                acquired_at = EXCLUDED.acquired_at, expires_at = EXCLUDED.expires_at
            WHERE resource_locks.expires_at <= {now}
            RETURNING key, owner, token, note, acquired_at, expires_at
            """).AsNoTracking().ToListAsync(ct);
        return rows.SingleOrDefault();
    }

    public async Task<ResourceLock?> RenewAsync(string key, Guid token, DateTimeOffset expiresAt, CancellationToken ct)
    {
        var rows = await db.ResourceLocks.FromSql($"""
            UPDATE resource_locks SET expires_at = {expiresAt}
            WHERE key = {key} AND token = {token}
            RETURNING key, owner, token, note, acquired_at, expires_at
            """).AsNoTracking().ToListAsync(ct);
        return rows.SingleOrDefault();
    }

    public async Task<bool> ReleaseAsync(string key, Guid token, CancellationToken ct) =>
        await db.ResourceLocks.Where(l => l.Key == key && l.Token == token).ExecuteDeleteAsync(ct) > 0;

    public async Task<bool> ForceReleaseAsync(string key, CancellationToken ct) =>
        await db.ResourceLocks.Where(l => l.Key == key).ExecuteDeleteAsync(ct) > 0;

    public Task<ResourceLock?> GetActiveAsync(string key, DateTimeOffset now, CancellationToken ct) =>
        db.ResourceLocks.AsNoTracking().FirstOrDefaultAsync(l => l.Key == key && l.ExpiresAt > now, ct);

    public async Task<IReadOnlyList<ResourceLock>> ListActiveAsync(string? keyPrefix, DateTimeOffset now, int limit, CancellationToken ct)
    {
        var q = db.ResourceLocks.AsNoTracking().Where(l => l.ExpiresAt > now);
        if (keyPrefix is not null) q = q.Where(l => l.Key.StartsWith(keyPrefix));
        return await q.OrderBy(l => l.Key).Take(limit).ToListAsync(ct);
    }
}
