using ArtifactServer.Application.Chats;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Locks;
using ArtifactServer.Application.Notifications;
using ArtifactServer.Application.Submissions;
using ArtifactServer.Application.Templates;
using ArtifactServer.Infrastructure.Chats;
using ArtifactServer.Infrastructure.Html;
using ArtifactServer.Infrastructure.Persistence;
using ArtifactServer.Infrastructure.Webhooks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "ArtifactServer";
    public const string DatabaseProviderKey = "ArtifactServer:DatabaseProvider";
    public const string PostgresProvider = "Postgres";
    public const string SqliteProvider = "Sqlite";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured (use dotnet user-secrets or an environment variable).");

        var provider = configuration[DatabaseProviderKey];
        if (string.IsNullOrWhiteSpace(provider) || provider.Equals(PostgresProvider, StringComparison.OrdinalIgnoreCase))
        {
            services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
        }
        else if (provider.Equals(SqliteProvider, StringComparison.OrdinalIgnoreCase))
        {
            services.AddDbContext<SqliteAppDbContext>(o => o.UseSqlite(SqliteConnectionString(connectionString)));
            // Repositories and startup code depend on AppDbContext; the SQLite context is one.
            services.AddScoped<AppDbContext>(sp => sp.GetRequiredService<SqliteAppDbContext>());
        }
        else
        {
            throw new InvalidOperationException(
                $"Unknown {DatabaseProviderKey} '{provider}'; expected '{PostgresProvider}' or '{SqliteProvider}'.");
        }

        services.AddScoped<IFormRepository, FormRepository>();
        services.AddScoped<ITemplateRepository, TemplateRepository>();
        services.AddScoped<ISubmissionRepository, SubmissionRepository>();
        services.AddScoped<ILockRepository, LockRepository>();
        services.AddScoped<IChatRepository, ChatRepository>();
        services.AddSingleton<IChatMarkdownRenderer, ChatMarkdownRenderer>();
        services.AddSingleton<IFormHtmlAnalyzer, AngleSharpFormHtmlAnalyzer>();

        services.AddHttpClient(WebhookSender.HttpClientName, (sp, c) => c.Timeout =
                TimeSpan.FromSeconds(Math.Max(1, sp.GetRequiredService<IOptions<ArtifactServerOptions>>().Value.WebhookTimeoutSeconds)))
            // A redirect would turn the POST into a GET and could point anywhere; treat it as a failure instead.
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            // The default HttpClient loggers write the full URL; webhook URLs often embed a token. WebhookSender logs redacted.
            .RemoveAllLoggers();
        services.AddSingleton<WebhookQueue>();
        services.AddSingleton<ISubmissionNotifier>(sp => sp.GetRequiredService<WebhookQueue>());
        services.AddSingleton<WebhookSender>();
        services.AddHostedService<WebhookDispatcher>();
        return services;
    }

    /// <summary>
    /// Migrates the database to the current model. On SQLite it also switches the file to WAL journaling, so readers
    /// (pages, SSE state reads) do not block the writer and the other way round; the setting persists in the file.
    /// </summary>
    public static async Task MigrateDatabaseAsync(this AppDbContext db, CancellationToken ct = default)
    {
        await db.Database.MigrateAsync(ct);
        if (db.Database.IsSqlite())
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
    }

    /// <summary>A relative Data Source is resolved against the app directory, not the process working directory.</summary>
    private static string SqliteConnectionString(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.DataSource))
            throw new InvalidOperationException($"The SQLite connection string 'ConnectionStrings:{ConnectionStringName}' has no Data Source.");
        if (builder.DataSource != ":memory:" && !builder.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && !Path.IsPathRooted(builder.DataSource))
            builder.DataSource = Path.Combine(AppContext.BaseDirectory, builder.DataSource);
        return builder.ToString();
    }
}
