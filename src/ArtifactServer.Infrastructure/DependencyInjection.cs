using ArtifactServer.Application.Common;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Locks;
using ArtifactServer.Application.Notifications;
using ArtifactServer.Application.Submissions;
using ArtifactServer.Application.Templates;
using ArtifactServer.Infrastructure.Html;
using ArtifactServer.Infrastructure.Persistence;
using ArtifactServer.Infrastructure.Webhooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "ArtifactServer";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured (use dotnet user-secrets or an environment variable).");

        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
        services.AddScoped<IFormRepository, FormRepository>();
        services.AddScoped<ITemplateRepository, TemplateRepository>();
        services.AddScoped<ISubmissionRepository, SubmissionRepository>();
        services.AddScoped<ILockRepository, LockRepository>();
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
}
