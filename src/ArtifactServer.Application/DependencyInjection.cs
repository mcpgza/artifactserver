using ArtifactServer.Application.Chats;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Locks;
using ArtifactServer.Application.Notifications;
using ArtifactServer.Application.Submissions;
using ArtifactServer.Application.Templates;
using Microsoft.Extensions.DependencyInjection;

namespace ArtifactServer.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ChangeFeed>();
        services.AddSingleton<IChangeNotifier>(sp => sp.GetRequiredService<ChangeFeed>());
        services.AddScoped<FormService>();
        services.AddScoped<TemplateService>();
        services.AddScoped<SubmissionService>();
        services.AddScoped<LockService>();
        services.AddScoped<ChatService>();
        return services;
    }
}
