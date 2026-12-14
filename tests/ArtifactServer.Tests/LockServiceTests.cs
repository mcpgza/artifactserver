using ArtifactServer.Application.Common;
using ArtifactServer.Application.Locks;
using ArtifactServer.Domain.Locks;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Tests;

public class LockServiceTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeLocks _repo = new();

    private LockService Service(int defaultTtl = 300, int maxTtl = 3600) => new(_repo,
        Options.Create(new ArtifactServerOptions { LockDefaultTtlSeconds = defaultTtl, LockMaxTtlSeconds = maxTtl }), _clock);

    [Fact]
    public async Task Second_agent_gets_holder_instead_of_lock()
    {
        var s = Service();
        var first = await s.AcquireAsync(new("submission:1", "agent-a", null, "summarizing"));
        var second = await s.AcquireAsync(new("submission:1", "agent-b", null, null));

        Assert.True(first.Acquired);
        Assert.NotNull(first.Token);
        Assert.Equal(_clock.Now.AddSeconds(300), first.Lock.ExpiresAt);
        Assert.False(second.Acquired);
        Assert.Null(second.Token);
        Assert.Equal("agent-a", second.Lock.Owner);
        Assert.Equal("summarizing", second.Lock.Note);
    }

    [Fact]
    public async Task Expired_lease_can_be_taken_and_old_token_stops_working()
    {
        var s = Service();
        var first = await s.AcquireAsync(new("k", "agent-a", 60, null));
        _clock.Now = _clock.Now.AddSeconds(61);

        var second = await s.AcquireAsync(new("k", "agent-b", null, null));
        Assert.True(second.Acquired);

        var ex = await Assert.ThrowsAsync<LockNotHeldException>(() => s.RenewAsync(new("k", first.Token, null)));
        Assert.Equal("agent-b", ex.Current?.Owner);
        await Assert.ThrowsAsync<LockNotHeldException>(() => s.ReleaseAsync(new("k", first.Token)));
    }

    [Fact]
    public async Task Renew_extends_from_now_and_release_frees_the_key()
    {
        var s = Service();
        var held = await s.AcquireAsync(new("k", "agent-a", 60, null));
        _clock.Now = _clock.Now.AddSeconds(50);

        var renewed = await s.RenewAsync(new("k", held.Token, 120));
        Assert.Equal(_clock.Now.AddSeconds(120), renewed.ExpiresAt);

        await s.ReleaseAsync(new("k", held.Token));
        Assert.Null(await s.GetAsync("k"));
        Assert.True((await s.AcquireAsync(new("k", "agent-b", null, null))).Acquired);
    }

    [Fact]
    public async Task List_returns_only_active_locks_with_prefix()
    {
        var s = Service();
        await s.AcquireAsync(new("submission:1", "a", 10, null));
        await s.AcquireAsync(new("submission:2", "a", 100, null));
        await s.AcquireAsync(new("report:weekly", "b", 100, null));
        _clock.Now = _clock.Now.AddSeconds(20);

        var keys = (await s.ListAsync("submission:")).Select(l => l.Key);
        Assert.Equal(["submission:2"], keys);
    }

    [Theory]
    [InlineData(null, "agent", null)]
    [InlineData("  ", "agent", null)]
    [InlineData("k", "", null)]
    [InlineData("k", "agent", 0)]
    [InlineData("k", "agent", 3601)]
    public async Task Invalid_acquire_is_rejected(string? key, string? owner, int? ttl) =>
        await Assert.ThrowsAsync<ValidationException>(() => Service().AcquireAsync(new(key, owner, ttl, null)));

    [Fact]
    public async Task Key_is_trimmed()
    {
        var s = Service();
        await s.AcquireAsync(new("  k  ", "agent-a", null, null));
        Assert.Equal("k", (await s.GetAsync("k"))?.Key);
    }

    [Fact]
    public async Task Force_release_of_missing_key_is_not_found() =>
        await Assert.ThrowsAsync<NotFoundException>(() => Service().ForceReleaseAsync("nothing"));

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>In-memory stand-in with the same semantics as the SQL in LockRepository.</summary>
    private sealed class FakeLocks : ILockRepository
    {
        private readonly Dictionary<string, ResourceLock> _rows = [];

        public Task<ResourceLock?> TryAcquireAsync(ResourceLock c, DateTimeOffset now, CancellationToken ct)
        {
            if (_rows.TryGetValue(c.Key, out var existing) && existing.ExpiresAt > now) return Task.FromResult<ResourceLock?>(null);
            _rows[c.Key] = c;
            return Task.FromResult<ResourceLock?>(c);
        }

        public Task<ResourceLock?> RenewAsync(string key, Guid token, DateTimeOffset expiresAt, CancellationToken ct)
        {
            if (!_rows.TryGetValue(key, out var l) || l.Token != token) return Task.FromResult<ResourceLock?>(null);
            // Rebuild with the new expiry (the entity has private setters).
            var renewed = ResourceLock.Create(l.Key, l.Owner, l.Note, l.AcquiredAt, expiresAt - l.AcquiredAt);
            typeof(ResourceLock).GetProperty(nameof(ResourceLock.Token))!.SetValue(renewed, l.Token);
            _rows[key] = renewed;
            return Task.FromResult<ResourceLock?>(renewed);
        }

        public Task<bool> ReleaseAsync(string key, Guid token, CancellationToken ct) =>
            Task.FromResult(_rows.TryGetValue(key, out var l) && l.Token == token && _rows.Remove(key));

        public Task<bool> ForceReleaseAsync(string key, CancellationToken ct) => Task.FromResult(_rows.Remove(key));

        public Task<ResourceLock?> GetActiveAsync(string key, DateTimeOffset now, CancellationToken ct) =>
            Task.FromResult(_rows.TryGetValue(key, out var l) && l.ExpiresAt > now ? l : null);

        public Task<IReadOnlyList<ResourceLock>> ListActiveAsync(string? keyPrefix, DateTimeOffset now, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ResourceLock>>(_rows.Values
                .Where(l => l.ExpiresAt > now && (keyPrefix is null || l.Key.StartsWith(keyPrefix, StringComparison.Ordinal)))
                .OrderBy(l => l.Key).Take(limit).ToList());
    }
}
