using ArtifactServer.Application.Common;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Web.Hosting;

/// <summary>
/// Remembers the base URL of the last HTTP request, for code that runs without an HttpContext
/// (Blazor interactive circuits).
/// </summary>
public sealed class RequestBaseUrlTracker
{
    private volatile string? _baseUrl;
    public string? BaseUrl => _baseUrl;
    public void Observe(HttpRequest request) => _baseUrl = $"{request.Scheme}://{request.Host}{request.PathBase}";
}

public sealed class PublicUrlProvider(
    IOptionsMonitor<ArtifactServerOptions> options,
    IHttpContextAccessor httpContextAccessor,
    RequestBaseUrlTracker tracker) : IPublicUrlProvider
{
    public string FillUrl(string slug) => $"{BaseUrl()}/f/{Uri.EscapeDataString(slug)}";
    public string AdminFormUrl(Guid formId) => $"{BaseUrl()}/admin/forms/{formId}";
    public string ChatUrl(string token) => $"{BaseUrl()}/c/{Uri.EscapeDataString(token)}";
    public string AdminChatUrl(Guid chatId) => $"{BaseUrl()}/admin/chats/{chatId}";

    private string BaseUrl()
    {
        var configured = options.CurrentValue.PublicBaseUrl;
        if (!string.IsNullOrWhiteSpace(configured)) return configured.TrimEnd('/');
        if (httpContextAccessor.HttpContext?.Request is { } r) return $"{r.Scheme}://{r.Host}{r.PathBase}";
        return tracker.BaseUrl ?? "http://localhost";
    }
}
