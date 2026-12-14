using ArtifactServer.Domain.Forms;

namespace ArtifactServer.Domain.Templates;

/// <summary>
/// A reusable form. Its content lives in numbered, immutable <see cref="FormTemplateVersion"/>s; every content change
/// adds a version. Forms created from a template (instances) stay on the version they were created from until they
/// are upgraded explicitly.
/// </summary>
public sealed class FormTemplate
{
    public const int MaxTitleLength = Form.MaxTitleLength;
    public const int MaxSlugLength = Form.MaxSlugLength;
    public const int MaxDescriptionLength = Form.MaxDescriptionLength;

    private FormTemplate() { }

    public Guid Id { get; private set; }
    public string Slug { get; private set; } = default!;
    public string Title { get; private set; } = default!;
    public string? Description { get; private set; }

    /// <summary>Number of the newest version (versions are 1, 2, ... without gaps).</summary>
    public int LatestVersion { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Creates the template and its version 1.</summary>
    public static (FormTemplate Template, FormTemplateVersion Version) Create(string slug, string title, string? description,
        string html, IEnumerable<TemplateParameter> parameters, IEnumerable<FormField> fields, string? changeNote, DateTimeOffset now)
    {
        var template = new FormTemplate
        {
            Id = Guid.CreateVersion7(now),
            Slug = slug,
            Title = title,
            Description = description,
            CreatedAt = now,
            UpdatedAt = now,
        };
        return (template, template.AddVersion(html, parameters, fields, changeNote, now));
    }

    /// <summary>Adds the next version. The caller persists the returned version.</summary>
    public FormTemplateVersion AddVersion(string html, IEnumerable<TemplateParameter> parameters, IEnumerable<FormField> fields,
        string? changeNote, DateTimeOffset now)
    {
        LatestVersion++;
        UpdatedAt = now;
        return FormTemplateVersion.Create(Id, LatestVersion, html, parameters, fields, changeNote, now);
    }

    public void ChangeSlug(string slug, DateTimeOffset now) { Slug = slug; UpdatedAt = now; }
    public void Rename(string title, DateTimeOffset now) { Title = title; UpdatedAt = now; }
    public void Describe(string? description, DateTimeOffset now) { Description = description; UpdatedAt = now; }
}
