using ArtifactServer.Domain.Forms;
using ArtifactServer.Domain.Templates;

namespace ArtifactServer.Application.Templates;

public sealed record TemplateSummaryDto(
    Guid Id, string Slug, string Title, string? Description, int LatestVersion,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int InstanceCount);

public sealed record TemplateVersionSummaryDto(int Number, DateTimeOffset CreatedAt, string? ChangeNote, int InstanceCount);

/// <summary>A form created from the template.</summary>
public sealed record TemplateInstanceDto(Guid Id, string Slug, string Title, int Version, bool IsOpen, string FillUrl,
    IReadOnlyDictionary<string, string> Parameters);

/// <summary>The template with its newest version's content, the version history and the instances.</summary>
public sealed record TemplateDetailsDto(
    Guid Id, string Slug, string Title, string? Description, int LatestVersion,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    IReadOnlyList<TemplateParameter> Parameters, IReadOnlyList<FormField> Fields, string? Html,
    IReadOnlyList<TemplateVersionSummaryDto> Versions, IReadOnlyList<TemplateInstanceDto> Instances);

public sealed record TemplateVersionDto(
    Guid TemplateId, int Number, DateTimeOffset CreatedAt, string? ChangeNote,
    IReadOnlyList<TemplateParameter> Parameters, IReadOnlyList<FormField> Fields, string Html);

public sealed record CreateTemplateRequest(string Title, string Html, IReadOnlyList<TemplateParameter>? Parameters = null,
    string? Slug = null, string? Description = null, string? ChangeNote = null);

/// <summary>
/// Partial update: null members are left unchanged. Html and/or Parameters add a new version (the missing one is
/// taken from the latest version); Title, Description and Slug change the template itself.
/// </summary>
public sealed record UpdateTemplateRequest(string? Title = null, string? Html = null,
    IReadOnlyList<TemplateParameter>? Parameters = null, string? Description = null, string? Slug = null,
    string? ChangeNote = null);

/// <summary>Creates a form from a template version (default: the latest).</summary>
public sealed record InstantiateTemplateRequest(string? Title = null, int? Version = null,
    IReadOnlyDictionary<string, string?>? Parameters = null, string? Slug = null, string? Description = null,
    bool IsOpen = true, bool ShareLatestSubmission = false);

/// <summary>
/// Re-renders an instance from another version (default: the latest) and/or with changed parameter values.
/// Given values override the current ones; parameters the target version does not declare are dropped.
/// </summary>
public sealed record UpgradeFormRequest(int? Version = null, IReadOnlyDictionary<string, string?>? Parameters = null);
