using ArtifactServer.Application.Locks;
using ArtifactServer.Domain.Locks;
using Microsoft.EntityFrameworkCore;

namespace ArtifactServer.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL: each operation is one SQL statement, so concurrent agents are serialized by the row lock on the key:
/// INSERT ... ON CONFLICT DO UPDATE ... WHERE takes over a row only if its lease has expired, and returns nothing
/// when another holder's lease is still running.
/// SQLite: the same single-statement upsert (SQLite runs one writer at a time); renew is an UPDATE with the token.
/// </summary>
internal sealed class LockRepository(AppDbContext db) : ILockRepository
{
    public async Task<ResourceLock?> TryAcquireAsync(ResourceLock c, DateTimeOffset now, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return await TryAcquirePortableAsync(c, now, ct);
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
        if (!db.Database.IsNpgsql())
        {
            var updated = await db.ResourceLocks.Where(l => l.Key == key && l.Token == token)
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.ExpiresAt, expiresAt), ct);
            return updated == 0 ? null : await db.ResourceLocks.AsNoTracking().SingleOrDefaultAsync(l => l.Key == key && l.Token == token, ct);
        }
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

    /// <summary>
    /// SQLite has the same upsert syntax; the statement reports whether it wrote a row. Times are bound as UTC ticks,
    /// the storage format of <see cref="SqliteAppDbContext"/> (raw SQL bypasses value converters).
    /// </summary>
    private async Task<ResourceLock?> TryAcquirePortableAsync(ResourceLock c, DateTimeOffset now, CancellationToken ct)
    {
        var written = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO resource_locks (key, owner, token, note, acquired_at, expires_at)
            VALUES ({c.Key}, {c.Owner}, {c.Token}, {c.Note}, {c.AcquiredAt.UtcTicks}, {c.ExpiresAt.UtcTicks})
            ON CONFLICT (key) DO UPDATE SET
                owner = excluded.owner, token = excluded.token, note = excluded.note,
                acquired_at = excluded.acquired_at, expires_at = excluded.expires_at
            WHERE resource_locks.expires_at <= {now.UtcTicks}
            """, ct);
        return written > 0 ? c : null;
    }
}
