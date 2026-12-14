using ArtifactServer.Domain.Forms;

namespace ArtifactServer.Application.Forms;

public sealed record FormSummaryDto(
    Guid Id, string Slug, string Title, string? Description, bool IsOpen,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int SubmissionCount, string FillUrl,
    Guid? TemplateId = null, int? TemplateVersion = null);

/// <summary>TemplateId/TemplateVersion are set for a form created from a template; Parameters are its parameter values.</summary>
public sealed record FormDetailsDto(
    Guid Id, string Slug, string Title, string? Description, bool IsOpen,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int SubmissionCount, string FillUrl,
    IReadOnlyList<FormField> Fields, string? Html, bool ShareLatestSubmission,
    Guid? TemplateId = null, int? TemplateVersion = null, IReadOnlyDictionary<string, string>? Parameters = null);

public sealed record CreateFormRequest(string Title, string Html, string? Slug = null, string? Description = null, bool IsOpen = true,
    bool ShareLatestSubmission = false);

/// <summary>Partial update: null members are left unchanged.</summary>
public sealed record UpdateFormRequest(string? Title = null, string? Html = null, string? Description = null, bool? IsOpen = null,
    bool? ShareLatestSubmission = null, string? Slug = null);

/// <summary>What the public fill-in page needs; no admin data. Parameters go to the form script (window.ArtifactServer.params).</summary>
/// <see cref="Version"/> and <see cref="LatestId"/> identify the rendered state for live updates (see <see cref="LiveFormStateDto"/>).
public sealed record PublicFormDto(string Slug, string Title, string? Description, bool IsOpen, string Html,
    LatestSubmissionDto? Latest = null, IReadOnlyDictionary<string, string>? Parameters = null,
    string Version = "", Guid? LatestId = null);

/// <summary>
/// What the public live-update stream sends. <see cref="Version"/> changes with every change of the form definition
/// (the page must be rendered again); <see cref="LatestId"/> and <see cref="Latest"/> change with the shared latest
/// submission (null when the form does not share it). <see cref="Exists"/> is false once the form was deleted.
/// </summary>
public sealed record LiveFormStateDto(bool Exists, string? Version, Guid? LatestId, LatestSubmissionDto? Latest)
{
    public static readonly LiveFormStateDto Deleted = new(false, null, null, null);
}

/// <summary>The latest submission handed to the form's script when the form shares it (see Form.ShareLatestSubmission).</summary>
public sealed record LatestSubmissionDto(DateTimeOffset SubmittedAt, IReadOnlyDictionary<string, string[]> Data);
