using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Locks;
using ArtifactServer.Application.Submissions;
using Microsoft.Extensions.DependencyInjection;

namespace ArtifactServer.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<FormService>();
        services.AddScoped<SubmissionService>();
        services.AddScoped<LockService>();
        return services;
    }
}
