using ArtifactServer.Application;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Locks;
using ArtifactServer.Application.Submissions;
using ArtifactServer.Application.Templates;
using ArtifactServer.Domain.Templates;
using ArtifactServer.Infrastructure;
using ArtifactServer.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ArtifactServer.Tests;

/// <summary>
/// The real services and repositories on a SQLite file, migrated with the SQLite migrations: the queries that order
/// and filter by time, the lock statements and the cascades must behave as on PostgreSQL.
/// </summary>
public sealed class SqlitePersistenceTests : IAsyncLifetime
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"artifactserver-test-{Guid.NewGuid():N}.db");
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        _services = BuildServices("Sqlite", $"Data Source={_file}");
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

    private ServiceProvider BuildServices(string provider, string connectionString)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ArtifactServer"] = connectionString,
            ["ArtifactServer:DatabaseProvider"] = provider,
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<ArtifactServerOptions>(_ => { });
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton<IPublicUrlProvider, Urls>();
        return services.BuildServiceProvider();
    }

    /// <summary>Each call gets its own scope (and DbContext), like separate requests.</summary>
    private async Task<T> Run<TService, T>(Func<TService, Task<T>> action) where TService : notnull
    {
        await using var scope = _services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private Task Run<TService>(Func<TService, Task> action) where TService : notnull =>
        Run<TService, bool>(async s => { await action(s); return true; });

    [Fact]
    public async Task Migrations_are_idempotent_and_the_file_uses_wal()
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.IsType<SqliteAppDbContext>(db);
        await db.MigrateDatabaseAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var mode = await db.Database.SqlQueryRaw<string>("SELECT journal_mode AS Value FROM pragma_journal_mode").SingleAsync();
        Assert.Equal("wal", mode);
    }

    [Fact]
    public async Task Forms_and_submissions_round_trip_with_time_ordering_and_cascade()
    {
        var form = await Run<FormService, FormDetailsDto>(s => s.CreateAsync(new CreateFormRequest(
            "Survey", "<form><input name=\"name\"><input name=\"color\"></form>", ShareLatestSubmission: true)));
        Assert.Equal(["name", "color"], form.Fields.Select(f => f.Name));

        var ids = new List<Guid>();
        foreach (var name in new[] { "Ann", "Bob", "Cy" })
        {
            _clock.Now += TimeSpan.FromMinutes(1);
            var r = await Run<SubmissionService, SubmitResult>(s => s.SubmitAsync(form.Slug,
                new SubmitRequest(new Dictionary<string, string[]> { ["name"] = [name], ["color"] = ["red", "blue"] })));
            ids.Add(r.SubmissionId);
        }

        var all = await Run<SubmissionService, PagedResult<SubmissionDto>>(s => s.ListAsync(form.Slug));
        Assert.Equal(3, all.Total);
        Assert.Equal(ids.AsEnumerable().Reverse(), all.Items.Select(i => i.Id)); // newest first
        Assert.Equal(["red", "blue"], all.Items[0].Data["color"]);
        Assert.Equal(_clock.Now, all.Items[0].SubmittedAt);

        var since = await Run<SubmissionService, PagedResult<SubmissionDto>>(s => s.ListAsync(form.Slug, all.Items[1].SubmittedAt));
        Assert.Equal([ids[2]], since.Items.Select(i => i.Id));

        var page = await Run<SubmissionService, PagedResult<SubmissionDto>>(s => s.ListAsync(form.Slug, offset: 1, limit: 1));
        Assert.Equal([ids[1]], page.Items.Select(i => i.Id));

        var pub = await Run<FormService, PublicFormDto?>(s => s.GetPublicAsync(form.Slug));
        Assert.Equal(ids[2], pub!.LatestId);

        var csv = await Run<SubmissionService, string>(s => s.ExportCsvAsync(form.Slug));
        Assert.Contains("Ann", csv);

        await Run<FormService>(s => s.DeleteAsync(form.Slug));
        await Assert.ThrowsAsync<NotFoundException>(() => Run<SubmissionService, SubmissionDto>(s => s.GetAsync(ids[0])));
        await using var scope = _services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Submissions.CountAsync());
    }

    [Fact]
    public async Task Templates_versions_instances_and_delete_detach()
    {
        var template = await Run<TemplateService, TemplateDetailsDto>(s => s.CreateAsync(new CreateTemplateRequest(
            "Signup", "<h1>{{event}}</h1><form><input name=\"email\"></form>", [new TemplateParameter("event", Required: true)])));
        var form = await Run<TemplateService, FormDetailsDto>(s => s.InstantiateAsync(template.Slug,
            new InstantiateTemplateRequest(Parameters: new Dictionary<string, string?> { ["event"] = "Q&A" })));
        Assert.Equal(1, form.TemplateVersion);

        _clock.Now += TimeSpan.FromMinutes(1);
        await Run<TemplateService, TemplateDetailsDto>(s => s.UpdateAsync(template.Slug,
            new UpdateTemplateRequest(Html: "<h2>{{event}}</h2><form><input name=\"email\"></form>", ChangeNote: "h2")));
        var upgraded = await Run<TemplateService, FormDetailsDto>(s => s.UpgradeFormAsync(form.Slug, new UpgradeFormRequest()));
        Assert.Equal(2, upgraded.TemplateVersion);
        Assert.Equal("Q&A", upgraded.Parameters!["event"]);

        _clock.Now += TimeSpan.FromMinutes(1);
        var second = await Run<TemplateService, TemplateDetailsDto>(s => s.CreateAsync(new CreateTemplateRequest(
            "Other", "<form><input name=\"x\"></form>")));
        var list = await Run<TemplateService, IReadOnlyList<TemplateSummaryDto>>(s => s.ListAsync());
        Assert.Equal([second.Id, template.Id], list.Select(t => t.Id)); // most recently updated first

        var details = await Run<TemplateService, TemplateDetailsDto>(s => s.GetAsync(template.Slug, includeHtml: false));
        Assert.Equal([2, 1], details.Versions.Select(v => v.Number));
        Assert.Single(details.Instances);

        await Run<TemplateService>(s => s.DeleteAsync(template.Slug));
        var detached = await Run<FormService, FormDetailsDto>(s => s.GetAsync(form.Slug, includeHtml: false));
        Assert.Null(detached.TemplateId);
    }

    [Fact]
    public async Task Locks_exclude_others_until_expiry_then_hand_over()
    {
        var first = await Run<LockService, AcquireLockResult>(s => s.AcquireAsync(new AcquireLockRequest("job:1", "a", 60, null)));
        Assert.True(first.Acquired);

        var blocked = await Run<LockService, AcquireLockResult>(s => s.AcquireAsync(new AcquireLockRequest("job:1", "b", 60, null)));
        Assert.False(blocked.Acquired);
        Assert.Equal("a", blocked.Lock.Owner);

        var renewed = await Run<LockService, LockDto>(s => s.RenewAsync(new RenewLockRequest("job:1", first.Token, 120)));
        Assert.Equal(_clock.Now.AddSeconds(120), renewed.ExpiresAt);
        await Assert.ThrowsAsync<LockNotHeldException>(() => Run<LockService>(s => s.ReleaseAsync(new ReleaseLockRequest("job:1", Guid.NewGuid()))));

        await Run<LockService, AcquireLockResult>(s => s.AcquireAsync(new AcquireLockRequest("other:1", "c", 60, null)));
        var jobs = await Run<LockService, IReadOnlyList<LockDto>>(s => s.ListAsync("job:"));
        Assert.Equal(["job:1"], jobs.Select(l => l.Key));

        _clock.Now += TimeSpan.FromSeconds(121);
        Assert.Null(await Run<LockService, LockDto?>(s => s.GetAsync("job:1")));
        var takeover = await Run<LockService, AcquireLockResult>(s => s.AcquireAsync(new AcquireLockRequest("job:1", "b", 60, null)));
        Assert.True(takeover.Acquired);
        Assert.Equal("b", takeover.Lock.Owner);
        await Assert.ThrowsAsync<LockNotHeldException>(() => Run<LockService, LockDto>(s => s.RenewAsync(new RenewLockRequest("job:1", first.Token, 60))));

        await Run<LockService>(s => s.ReleaseAsync(new ReleaseLockRequest("job:1", takeover.Token)));
        await Run<LockService>(s => s.ForceReleaseAsync("other:1"));
        Assert.Empty(await Run<LockService, IReadOnlyList<LockDto>>(s => s.ListAsync()));
    }

    [Fact]
    public async Task Concurrent_acquires_grant_the_lock_once()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Run<LockService, AcquireLockResult>(s => s.AcquireAsync(new AcquireLockRequest("race", $"agent-{i}", 60, null)))));
        Assert.Single(results, r => r.Acquired);
    }

    [Fact]
    public void Unknown_provider_is_rejected()
    {
        var e = Assert.Throws<InvalidOperationException>(() => BuildServices("Oracle", "x"));
        Assert.Contains("Oracle", e.Message);
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Urls : IPublicUrlProvider
    {
        public string FillUrl(string slug) => $"https://test/f/{slug}";
        public string AdminFormUrl(Guid formId) => $"https://test/admin/forms/{formId}";
        public string ChatUrl(string token) => $"https://test/c/{token}";
        public string AdminChatUrl(Guid chatId) => $"https://test/admin/chats/{chatId}";
    }
}
