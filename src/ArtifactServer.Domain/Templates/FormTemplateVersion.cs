using ArtifactServer.Domain.Forms;

namespace ArtifactServer.Domain.Templates;

/// <summary>One immutable snapshot of a template: HTML with <c>{{name}}</c> placeholders and the declared parameters.</summary>
public sealed class FormTemplateVersion
{
    public const int MaxChangeNoteLength = 500;

    private FormTemplateVersion() { }

    public Guid Id { get; private set; }
    public Guid TemplateId { get; private set; }
    public int Number { get; private set; }
    public string Html { get; private set; } = default!;
    public List<TemplateParameter> Parameters { get; private set; } = [];

    /// <summary>Fields detected in the HTML (placeholders not filled in).</summary>
    public List<FormField> Fields { get; private set; } = [];
    public string? ChangeNote { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    internal static FormTemplateVersion Create(Guid templateId, int number, string html, IEnumerable<TemplateParameter> parameters,
        IEnumerable<FormField> fields, string? changeNote, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        TemplateId = templateId,
        Number = number,
        Html = html,
        Parameters = parameters.ToList(),
        Fields = fields.ToList(),
        ChangeNote = changeNote,
        CreatedAt = now,
    };
}
