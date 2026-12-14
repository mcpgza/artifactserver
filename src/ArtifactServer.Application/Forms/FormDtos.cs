using ArtifactServer.Domain.Forms;

namespace ArtifactServer.Application.Forms;

public sealed record FormSummaryDto(
    Guid Id, string Slug, string Title, string? Description, bool IsOpen,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int SubmissionCount, string FillUrl);

public sealed record FormDetailsDto(
    Guid Id, string Slug, string Title, string? Description, bool IsOpen,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int SubmissionCount, string FillUrl,
    IReadOnlyList<FormField> Fields, string? Html, bool ShareLatestSubmission);

public sealed record CreateFormRequest(string Title, string Html, string? Slug = null, string? Description = null, bool IsOpen = true,
    bool ShareLatestSubmission = false);

/// <summary>Partial update: null members are left unchanged.</summary>
public sealed record UpdateFormRequest(string? Title = null, string? Html = null, string? Description = null, bool? IsOpen = null,
    bool? ShareLatestSubmission = null, string? Slug = null);

/// <summary>What the public fill-in page needs; no admin data.</summary>
public sealed record PublicFormDto(string Slug, string Title, string? Description, bool IsOpen, string Html,
    LatestSubmissionDto? Latest = null);

/// <summary>The latest submission handed to the form's script when the form shares it (see Form.ShareLatestSubmission).</summary>
public sealed record LatestSubmissionDto(DateTimeOffset SubmittedAt, IReadOnlyDictionary<string, string[]> Data);
