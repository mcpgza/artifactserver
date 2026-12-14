using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using ArtifactServer.Application.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Web.Auth;

public static class AuthConstants
{
    public const string ApiKeyScheme = "ApiKey";
    public const string SelectorScheme = "ApiKeyOrCookie";
    public const string ApiKeyHeader = "X-Api-Key";
    public const string AdminPolicy = "Admin";
}

/// <summary>Constant-time comparison against the configured keys (re-read on configuration reload).</summary>
public sealed class ApiKeyValidator(IOptionsMonitor<ArtifactServerOptions> options)
{
    public bool HasKeys => options.CurrentValue.ApiKeys.Any(k => !string.IsNullOrWhiteSpace(k));

    public bool IsValid(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate)) return false;
        var candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        var match = false;
        foreach (var key in options.CurrentValue.ApiKeys.Where(k => !string.IsNullOrWhiteSpace(k)))
            match |= CryptographicOperations.FixedTimeEquals(candidateHash, SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return match;
    }

    /// <summary>Reads "X-Api-Key: key" or "Authorization: Bearer key".</summary>
    public static string? ReadKey(HttpRequest request)
    {
        if (request.Headers.TryGetValue(AuthConstants.ApiKeyHeader, out var h) && !string.IsNullOrWhiteSpace(h)) return h.ToString().Trim();
        var auth = request.Headers.Authorization.ToString();
        return auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth["Bearer ".Length..].Trim() : null;
    }

    public static bool HasKeyHeader(HttpRequest request) => ReadKey(request) is not null;
}

public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ApiKeyValidator validator)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var key = ApiKeyValidator.ReadKey(Request);
        if (key is null) return Task.FromResult(AuthenticateResult.NoResult());
        if (!validator.IsValid(key)) return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "api-client"), new Claim(ClaimTypes.Role, "admin")], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }
}
