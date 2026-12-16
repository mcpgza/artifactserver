using System.Text;
using System.Text.Json;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Locks;
using ArtifactServer.Application.Submissions;
using ArtifactServer.Application.Templates;
using ArtifactServer.Web.Auth;
using ArtifactServer.Web.Mcp;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Web.Endpoints;

public static class ApiEndpoints
{
    public const string PublicSubmitRateLimitPolicy = "public-submit";

    public static IEndpointRouteBuilder MapArtifactServerApi(this IEndpointRouteBuilder app)
    {
        // ---- Admin API (API key or admin cookie) ----
        var api = app.MapGroup("/api").RequireAuthorization(AuthConstants.AdminPolicy);

        // Same text as the MCP get_authoring_guide tool, for clients that cannot use MCP (e.g. the CLI skill).
        api.MapGet("/authoring-guide", (IOptions<ArtifactServerOptions> options) =>
            Results.Text(AuthoringGuide.Build(options.Value), "text/markdown; charset=utf-8"));

        api.MapGet("/forms", (FormService s, CancellationToken ct) => s.ListAsync(ct));

        api.MapPost("/forms", async (CreateFormRequest req, FormService s, CancellationToken ct) =>
        {
            var created = await s.CreateAsync(req, ct);
            return Results.Created($"/api/forms/{created.Id}", created);
        });

        api.MapGet("/forms/{form}", (string form, bool? includeHtml, FormService s, CancellationToken ct) =>
            s.GetAsync(form, includeHtml ?? false, ct));

        api.MapPatch("/forms/{form}", (string form, UpdateFormRequest req, FormService s, CancellationToken ct) =>
            s.UpdateAsync(form, req, ct));

        api.MapDelete("/forms/{form}", async (string form, FormService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(form, ct);
            return Results.NoContent();
        });

        api.MapPost("/forms/{form}/upgrade", (string form, UpgradeFormRequest req, TemplateService s, CancellationToken ct) =>
            s.UpgradeFormAsync(form, req, ct));

        api.MapPost("/forms/{form}/detach", (string form, TemplateService s, CancellationToken ct) =>
            s.DetachFormAsync(form, ct));

        // ---- Templates ----
        api.MapGet("/templates", (TemplateService s, CancellationToken ct) => s.ListAsync(ct));

        api.MapPost("/templates", async (CreateTemplateRequest req, TemplateService s, CancellationToken ct) =>
        {
            var created = await s.CreateAsync(req, ct);
            return Results.Created($"/api/templates/{created.Id}", created);
        });

        api.MapGet("/templates/{template}", (string template, bool? includeHtml, TemplateService s, CancellationToken ct) =>
            s.GetAsync(template, includeHtml ?? false, ct));

        api.MapPatch("/templates/{template}", (string template, UpdateTemplateRequest req, TemplateService s, CancellationToken ct) =>
            s.UpdateAsync(template, req, ct));

        api.MapDelete("/templates/{template}", async (string template, TemplateService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(template, ct);
            return Results.NoContent();
        });

        api.MapGet("/templates/{template}/versions/{version:int}", (string template, int version, TemplateService s,
            CancellationToken ct) => s.GetVersionAsync(template, version, ct));

        api.MapPost("/templates/{template}/instances", async (string template, InstantiateTemplateRequest req, TemplateService s,
            CancellationToken ct) =>
        {
            var created = await s.InstantiateAsync(template, req, ct);
            return Results.Created($"/api/forms/{created.Id}", created);
        });

        api.MapGet("/forms/{form}/submissions", (string form, DateTimeOffset? since, int? offset, int? limit,
            SubmissionService s, CancellationToken ct) => s.ListAsync(form, since, offset ?? 0, limit ?? 100, ct));

        api.MapGet("/forms/{form}/submissions.csv", async (string form, SubmissionService s, CancellationToken ct) =>
        {
            var csv = await s.ExportCsvAsync(form, ct);
            // UTF-8 BOM so Excel detects the encoding of accented characters.
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", $"{form}-submissions.csv");
        });

        api.MapGet("/submissions/{id:guid}", (Guid id, SubmissionService s, CancellationToken ct) => s.GetAsync(id, ct));

        api.MapDelete("/submissions/{id:guid}", async (Guid id, SubmissionService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        // ---- Resource locks (keys can contain '/' and ':', so they travel in the body or the query) ----
        api.MapPost("/locks/acquire", async (AcquireLockRequest req, LockService s, CancellationToken ct) =>
        {
            var result = await s.AcquireAsync(req, ct);
            return result.Acquired ? Results.Ok(result) : Results.Json(result, statusCode: StatusCodes.Status409Conflict);
        });

        api.MapPost("/locks/renew", (RenewLockRequest req, LockService s, CancellationToken ct) => s.RenewAsync(req, ct));

        api.MapPost("/locks/release", async (ReleaseLockRequest req, LockService s, CancellationToken ct) =>
        {
            await s.ReleaseAsync(req, ct);
            return Results.NoContent();
        });

        api.MapGet("/locks", async (string? key, string? prefix, LockService s, CancellationToken ct) =>
            key is null
                ? Results.Ok(await s.ListAsync(prefix, ct))
                : await s.GetAsync(key, ct) is { } current ? Results.Ok(current) : Results.NotFound());

        api.MapDelete("/locks", async (string? key, LockService s, CancellationToken ct) =>
        {
            await s.ForceReleaseAsync(key, ct);
            return Results.NoContent();
        });

        // ---- Public submission endpoint (called by the fill-in page) ----
        app.MapPost("/api/public/forms/{slug}/submissions", async (string slug, HttpContext ctx,
            SubmissionService s, IOptions<ArtifactServerOptions> options, CancellationToken ct) =>
        {
            // Body is read manually so the per-endpoint size limit applies before deserialization.
            var max = options.Value.MaxSubmissionBytes;
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } sizeFeature)
                sizeFeature.MaxRequestBodySize = max;
            if (ctx.Request.ContentLength > max)
                throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);

            var req = await JsonSerializer.DeserializeAsync<SubmitRequest>(ctx.Request.Body, JsonSerializerOptions.Web, ct)
                      ?? new SubmitRequest(null);
            var result = await s.SubmitAsync(slug, req, ct);
            return Results.Ok(result);
        })
        .AllowAnonymous()
        .RequireRateLimiting(PublicSubmitRateLimitPolicy);

        return app;
    }
}
