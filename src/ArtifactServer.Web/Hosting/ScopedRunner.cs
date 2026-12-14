namespace ArtifactServer.Web.Hosting;

/// <summary>
/// Runs each UI operation in its own DI scope. A Blazor Server circuit lives for minutes or hours, so a
/// circuit-scoped DbContext would accumulate tracked entities and could be used concurrently.
/// </summary>
public sealed class ScopedRunner(IServiceScopeFactory scopes)
{
    public async Task<T> Run<TService, T>(Func<TService, Task<T>> action) where TService : notnull
    {
        await using var scope = scopes.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public async Task Run<TService>(Func<TService, Task> action) where TService : notnull
    {
        await using var scope = scopes.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
