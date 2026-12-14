namespace ArtifactServer.Domain.Forms;

public sealed class Form
{
    public const int MaxTitleLength = 200;
    public const int MaxSlugLength = 80;
    public const int MaxDescriptionLength = 2000;

    private Form() { }

    public Guid Id { get; private set; }
    public string Slug { get; private set; } = default!;
    public string Title { get; private set; } = default!;
    public string? Description { get; private set; }
    public string Html { get; private set; } = default!;
    public List<FormField> Fields { get; private set; } = [];
    public bool IsOpen { get; private set; }

    /// <summary>
    /// When set, the public fill-in page hands the latest submission to the form's script (window.ArtifactServer.latest),
    /// so a form can continue from its last saved state (e.g. a board). Anyone with the link can then see that submission.
    /// </summary>
    public bool ShareLatestSubmission { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Template this form was created from; null for a standalone form or after detaching.</summary>
    public Guid? TemplateId { get; private set; }

    /// <summary>Template version the HTML was rendered from; set together with <see cref="TemplateId"/>.</summary>
    public int? TemplateVersion { get; private set; }

    /// <summary>
    /// Parameter values of a template instance (all declared parameters, resolved), handed to the form script as
    /// window.ArtifactServer.params. Kept after detaching, because the HTML's script may still read them.
    /// </summary>
    public Dictionary<string, string> Parameters { get; private set; } = [];

    public static Form Create(string slug, string title, string? description, string html,
        IEnumerable<FormField> fields, bool isOpen, DateTimeOffset now, bool shareLatestSubmission = false) => new()
    {
        Id = Guid.CreateVersion7(now),
        Slug = slug,
        Title = title,
        Description = description,
        Html = html,
        Fields = fields.ToList(),
        IsOpen = isOpen,
        ShareLatestSubmission = shareLatestSubmission,
        CreatedAt = now,
        UpdatedAt = now,
    };

    public void ChangeSlug(string slug, DateTimeOffset now) { Slug = slug; UpdatedAt = now; }
    public void Rename(string title, DateTimeOffset now) { Title = title; UpdatedAt = now; }
    public void Describe(string? description, DateTimeOffset now) { Description = description; UpdatedAt = now; }
    public void SetOpen(bool isOpen, DateTimeOffset now) { IsOpen = isOpen; UpdatedAt = now; }
    public void SetShareLatestSubmission(bool share, DateTimeOffset now) { ShareLatestSubmission = share; UpdatedAt = now; }

    public void ReplaceHtml(string html, IEnumerable<FormField> fields, DateTimeOffset now)
    {
        Html = html;
        Fields = fields.ToList();
        UpdatedAt = now;
    }

    /// <summary>Links the form to a template version and sets the HTML rendered from it with these parameter values.</summary>
    public void ApplyTemplate(Guid templateId, int version, IReadOnlyDictionary<string, string> parameters, string html,
        IEnumerable<FormField> fields, DateTimeOffset now)
    {
        TemplateId = templateId;
        TemplateVersion = version;
        Parameters = new Dictionary<string, string>(parameters);
        ReplaceHtml(html, fields, now);
    }

    /// <summary>Turns an instance into a standalone form: HTML and parameter values stay, the template link goes.</summary>
    public void DetachFromTemplate(DateTimeOffset now)
    {
        TemplateId = null;
        TemplateVersion = null;
        UpdatedAt = now;
    }
}
