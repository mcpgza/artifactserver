using System.Text.Json;
using ArtifactServer.Application.Chats;
using ArtifactServer.Application.Common;
using ArtifactServer.Domain.Chats;
using ArtifactServer.Web.Auth;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Web.Endpoints;

/// <summary>
/// Chats: the agent side under /api/chats (API key or admin cookie), the human side under /api/public/chats/{token}
/// (the secret link is the only credential). Messages are sent as JSON, or as multipart/form-data (field "text" and
/// one or more "file" parts) to attach files.
/// </summary>
public static class ChatEndpoints
{
    public static IEndpointRouteBuilder MapChatApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/chats").RequireAuthorization(AuthConstants.AdminPolicy);

        api.MapGet("", (ChatService s, CancellationToken ct) => s.ListAsync(ct));

        api.MapPost("", async (CreateChatRequest req, ChatService s, CancellationToken ct) =>
        {
            var created = await s.CreateAsync(req, ct);
            return Results.Created($"/api/chats/{created.Id}", created);
        });

        api.MapGet("/{id:guid}", (Guid id, ChatService s, CancellationToken ct) => s.GetAsync(id, ct));

        api.MapPatch("/{id:guid}", (Guid id, RenameChatRequest req, ChatService s, CancellationToken ct) =>
            s.RenameAsync(id, req.Title, ct));

        api.MapDelete("/{id:guid}", async (Guid id, ChatService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        api.MapPost("/{id:guid}/revoke", (Guid id, ChatService s, CancellationToken ct) => s.RevokeLinkAsync(id, ct));

        api.MapPost("/{id:guid}/rotate-link", (Guid id, ChatService s, CancellationToken ct) => s.RotateLinkAsync(id, ct));

        api.MapPost("/{id:guid}/messages", async (Guid id, HttpContext ctx, ChatService s, IOptions<ArtifactServerOptions> options,
            CancellationToken ct) =>
        {
            var o = options.Value;
            if (ctx.Request.HasFormContentType)
            {
                LimitBody(ctx, MultipartLimit(o));
                var (text, files) = await ReadMultipartAsync(ctx, o, ct);
                return Results.Ok(await s.SendAsync(id, new SendChatMessageRequest(text), files, ct));
            }
            LimitBody(ctx, (long)o.MaxFormHtmlLength * 4 + (long)o.MaxChatMessageLength * 4 + 64 * 1024);
            var req = await JsonSerializer.DeserializeAsync<SendChatMessageRequest>(ctx.Request.Body, JsonSerializerOptions.Web, ct)
                      ?? new SendChatMessageRequest(null);
            return Results.Ok(await s.SendAsync(id, req, null, ct));
        });

        // Long poll: with wait > 0 the request returns as soon as a matching message exists, or after wait seconds
        // (capped by ArtifactServer:ChatMaxWaitSeconds) with an empty list. Pass the returned lastNumber as the next "after".
        api.MapGet("/{id:guid}/messages", (Guid id, int? after, int? limit, string? author, int? wait, ChatService s,
            CancellationToken ct) =>
            s.ListMessagesAsync(id, after ?? 0, limit ?? 100, ParseAuthor(author), TimeSpan.FromSeconds(Math.Max(0, wait ?? 0)),
                forPage: false, ct));

        api.MapGet("/{id:guid}/files/{fileId:guid}", async (Guid id, Guid fileId, HttpContext ctx, ChatService s, CancellationToken ct) =>
            FileResult(ctx, await s.GetAttachmentAsync(id, fileId, ct)));

        // ---- Human side: the token in the URL is the credential ----
        var pub = app.MapGroup("/api/public/chats/{token}").AllowAnonymous();
        pub.AddEndpointFilter(async (context, next) =>
        {
            // The token is a secret: keep it out of referrers and caches.
            context.HttpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });

        pub.MapGet("/messages", (string token, int? after, int? limit, ChatService s, CancellationToken ct) =>
            s.ListPublicMessagesAsync(token, after ?? 0, limit ?? 200, ct));

        pub.MapPost("/messages", async (string token, HttpContext ctx, ChatService s, IOptions<ArtifactServerOptions> options,
            CancellationToken ct) =>
        {
            var o = options.Value;
            if (ctx.Request.HasFormContentType)
            {
                LimitBody(ctx, MultipartLimit(o));
                var (text, files) = await ReadMultipartAsync(ctx, o, ct);
                return Results.Ok(await s.SendHumanAsync(token, new HumanMessageRequest(text), files, ct));
            }
            LimitBody(ctx, (long)o.MaxChatMessageLength * 4 + 16 * 1024);
            var req = await JsonSerializer.DeserializeAsync<HumanMessageRequest>(ctx.Request.Body, JsonSerializerOptions.Web, ct)
                      ?? new HumanMessageRequest(null);
            return Results.Ok(await s.SendHumanAsync(token, req, null, ct));
        }).RequireRateLimiting(ApiEndpoints.PublicSubmitRateLimitPolicy);

        pub.MapPost("/messages/{id:guid}/answer", async (string token, Guid id, HttpContext ctx, ChatService s,
            IOptions<ArtifactServerOptions> options, CancellationToken ct) =>
        {
            LimitBody(ctx, options.Value.MaxSubmissionBytes);
            var req = await JsonSerializer.DeserializeAsync<ChatAnswerRequest>(ctx.Request.Body, JsonSerializerOptions.Web, ct)
                      ?? new ChatAnswerRequest(null);
            return Results.Ok(await s.AnswerAsync(token, id, req, ct));
        }).RequireRateLimiting(ApiEndpoints.PublicSubmitRateLimitPolicy);

        pub.MapGet("/files/{fileId:guid}", async (string token, Guid fileId, HttpContext ctx, ChatService s, CancellationToken ct) =>
            await s.GetPublicAttachmentAsync(token, fileId, ct) is { } file ? FileResult(ctx, file) : Results.NotFound());

        return app;
    }

    /// <summary>
    /// Always a download (Content-Disposition: attachment), never rendered by the browser: an uploaded HTML or SVG file
    /// must not run as a page of this site. nosniff and a sandbox CSP back this up.
    /// </summary>
    private static IResult FileResult(HttpContext ctx, ChatFile file)
    {
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        ctx.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        return Results.File(file.Content, file.ContentType, file.FileName);
    }

    private static ChatAuthor? ParseAuthor(string? author) => author?.Trim().ToLowerInvariant() switch
    {
        null or "" or "any" => null,
        "human" => ChatAuthor.Human,
        "agent" => ChatAuthor.Agent,
        _ => throw ValidationException.For("author", "author must be human, agent or any."),
    };

    private static long MultipartLimit(ArtifactServerOptions o) =>
        (long)o.MaxChatAttachmentBytes * Math.Max(1, o.MaxChatAttachmentsPerMessage) + (long)o.MaxChatMessageLength * 4 + 256 * 1024;

    /// <summary>The per-endpoint body limit applies before anything is read.</summary>
    private static void LimitBody(HttpContext ctx, long max)
    {
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } sizeFeature)
            sizeFeature.MaxRequestBodySize = max;
        if (ctx.Request.ContentLength > max)
            throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
    }

    private static async Task<(string? Text, IReadOnlyList<ChatFileInput> Files)> ReadMultipartAsync(HttpContext ctx,
        ArtifactServerOptions o, CancellationToken ct)
    {
        var form = await ctx.Request.ReadFormAsync(ct);
        if (form.Files.Count > o.MaxChatAttachmentsPerMessage)
            throw ValidationException.For("files", $"At most {o.MaxChatAttachmentsPerMessage} files per message.");
        var files = new List<ChatFileInput>(form.Files.Count);
        foreach (var f in form.Files)
        {
            if (f.Length > o.MaxChatAttachmentBytes)
                throw ValidationException.For("files", $"File '{f.FileName}' is larger than {o.MaxChatAttachmentBytes} bytes.");
            using var buffer = new MemoryStream((int)f.Length);
            await f.CopyToAsync(buffer, ct);
            files.Add(new ChatFileInput(f.FileName, f.ContentType, buffer.ToArray()));
        }
        var text = form.TryGetValue("text", out var t) ? t.ToString() : null;
        return (text, files);
    }
}

public sealed record RenameChatRequest(string? Title);
