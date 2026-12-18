using System.Text.Json;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Locks;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace ArtifactServer.Web.Hosting;

/// <summary>Maps application exceptions to RFC 9457 problem details for /api requests. Other paths fall through to the error page.</summary>
public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        // Use the path of the failed request, not the (possibly re-executed) current one.
        var path = context.Features.Get<IExceptionHandlerPathFeature>()?.Path ?? context.Request.Path.Value ?? "";
        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) return false;

        ProblemDetails problem = exception switch
        {
            ValidationException v => new ValidationProblemDetails(v.Errors.ToDictionary(e => e.Key, e => e.Value))
                { Status = 400, Title = "Validation failed." },
            NotFoundException n => new ProblemDetails { Status = 404, Title = "Not found.", Detail = n.Message },
            LockNotHeldException l => new ProblemDetails
            {
                Status = 409, Title = "Lock not held.", Detail = l.Message,
                Extensions = { ["currentLock"] = l.Current },
            },
            ConcurrencyConflictException => new ProblemDetails { Status = 409, Title = "Conflict.", Detail = "Another update happened at the same time. Please try again." },
            FormClosedException => new ProblemDetails { Status = 409, Title = "Form closed.", Detail = "This form is not accepting responses at the moment." },
            BadHttpRequestException b => new ProblemDetails { Status = b.StatusCode, Title = "Bad request.", Detail = b.StatusCode == 413 ? "The submitted data is too large." : b.Message },
            JsonException => new ProblemDetails { Status = 400, Title = "Invalid JSON." },
            _ => new ProblemDetails { Status = 500, Title = "Unexpected error." },
        };
        if (problem.Status == 500) logger.LogError(exception, "Unhandled API error on {Path}", path);

        // Written directly (not via IProblemDetailsService) so the result does not depend on the request's Accept header.
        context.Response.StatusCode = problem.Status!.Value;
        await context.Response.WriteAsJsonAsync(problem, problem.GetType(), JsonSerializerOptions.Web, "application/problem+json", ct);
        return true;
    }
}
