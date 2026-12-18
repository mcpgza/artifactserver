using System.Threading.RateLimiting;
using ArtifactServer.Application;
using ArtifactServer.Application.Common;
using ArtifactServer.Infrastructure;
using ArtifactServer.Infrastructure.Persistence;
using ArtifactServer.Web.Auth;
using ArtifactServer.Web.Components;
using ArtifactServer.Web.Endpoints;
using ArtifactServer.Web.Hosting;
using ArtifactServer.Web.Mcp;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ArtifactServerOptions>(builder.Configuration.GetSection(ArtifactServerOptions.SectionName));
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<RequestBaseUrlTracker>();
builder.Services.AddScoped<IPublicUrlProvider, PublicUrlProvider>();
builder.Services.AddSingleton<ApiKeyValidator>();
builder.Services.AddSingleton<ScopedRunner>();
builder.Services.AddSingleton<LiveUpdates>();

// Authentication: requests carrying an API key use the ApiKey scheme, everything else the admin cookie.
builder.Services.AddAuthentication(AuthConstants.SelectorScheme)
    .AddPolicyScheme(AuthConstants.SelectorScheme, null, o =>
        o.ForwardDefaultSelector = ctx => ApiKeyValidator.HasKeyHeader(ctx.Request)
            ? AuthConstants.ApiKeyScheme
            : CookieAuthenticationDefaults.AuthenticationScheme)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(AuthConstants.ApiKeyScheme, null)
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, o =>
    {
        o.LoginPath = "/login";
        o.Cookie.Name = "as_admin";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.SlidingExpiration = true;
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        // API and MCP clients get 401/403 instead of a redirect to the login page.
        o.Events.OnRedirectToLogin = ctx => RejectOrRedirect(ctx, StatusCodes.Status401Unauthorized);
        o.Events.OnRedirectToAccessDenied = ctx => RejectOrRedirect(ctx, StatusCodes.Status403Forbidden);
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AuthConstants.AdminPolicy, p => p.RequireAuthenticatedUser().RequireRole("admin"));
builder.Services.AddCascadingAuthenticationState();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(ApiEndpoints.PublicSubmitRateLimitPolicy, ctx =>
    {
        var perMinute = builder.Configuration.GetSection(ArtifactServerOptions.SectionName)
            .Get<ArtifactServerOptions>()?.SubmissionsPerMinutePerIp ?? new ArtifactServerOptions().SubmissionsPerMinutePerIp;
        return RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });
});

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();

builder.Services.AddMcpServer(o => o.ServerInfo = new() { Name = "artifactserver", Version = "1.0.0" })
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<ArtifactServerTools>();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

if (!app.Services.GetRequiredService<ApiKeyValidator>().HasKeys)
    app.Logger.LogWarning("No API key configured (ArtifactServer:ApiKeys). The admin UI, REST API and MCP endpoint will reject every request.");

var invalidEmbedOrigins = EmbedOrigins.Invalid(app.Services.GetRequiredService<IOptions<ArtifactServerOptions>>().Value.EmbedAllowedOrigins);
if (invalidEmbedOrigins.Count > 0)
    app.Logger.LogWarning("Ignored ArtifactServer:EmbedAllowedOrigins entries (expected scheme://host[:port]): {Origins}",
        string.Join(", ", invalidEmbedOrigins));

if (app.Configuration.GetValue("ArtifactServer:ApplyMigrationsOnStartup", true))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().MigrateDatabaseAsync();
}

app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandlingPath = "/Error", CreateScopeForErrors = true });
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
// API and MCP clients need the raw status code (401, 404, ...), not a re-executed HTML page.
// A re-executed POST would even turn into a 400 from Blazor's form handling.
app.Use((ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/mcp"))
        ctx.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>()?.Enabled = false;
    return next(ctx);
});
app.UseHttpsRedirection();

// Framing: everything keeps 'self' (antiforgery sets X-Frame-Options, the Blazor endpoint CSP frame-ancestors).
// Only /embed/* may also be framed by ArtifactServer:EmbedAllowedOrigins. OnStarting runs after rendering has set
// those headers, so the replacement below wins.
app.Use((ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/embed"))
    {
        ctx.Response.OnStarting(() =>
        {
            var allowed = EmbedOrigins.Parse(ctx.RequestServices.GetRequiredService<IOptionsMonitor<ArtifactServerOptions>>()
                .CurrentValue.EmbedAllowedOrigins);
            ctx.Response.Headers.Remove("X-Frame-Options");
            ctx.Response.Headers.ContentSecurityPolicy = EmbedOrigins.FrameAncestors(allowed);
            return Task.CompletedTask;
        });
    }
    return next(ctx);
});

// The chat page's URL carries the secret token: no referrer to linked sites, no caching, no indexing.
app.Use((ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/c"))
    {
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
    }
    return next(ctx);
});

app.Use((ctx, next) =>
{
    ctx.RequestServices.GetRequiredService<RequestBaseUrlTracker>().Observe(ctx.Request);
    return next(ctx);
});

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapArtifactServerApi();
app.MapChatApi();
app.MapLiveUpdates();
app.MapMcp("/mcp").RequireAuthorization(AuthConstants.AdminPolicy);
app.MapPost("/logout", async (HttpContext ctx) =>
{
    await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.LocalRedirect("/login");
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

static Task RejectOrRedirect(RedirectContext<CookieAuthenticationOptions> ctx, int status)
{
    if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/mcp"))
    {
        ctx.Response.StatusCode = status;
        if (status == StatusCodes.Status401Unauthorized)
            ctx.Response.Headers.WWWAuthenticate = "Bearer";
    }
    else
        ctx.Response.Redirect(ctx.RedirectUri);
    return Task.CompletedTask;
}

public partial class Program;
