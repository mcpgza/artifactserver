using ArtifactServer.Application.Common;
using ArtifactServer.Application.Templates;
using ArtifactServer.Domain.Templates;

namespace ArtifactServer.Web.Components.Shared;

/// <summary>Editable row of <see cref="ParameterEditor"/>; converted to a <see cref="TemplateParameter"/> on save.</summary>
public sealed class ParameterRow
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = TemplateParameterTypes.Text;
    public string? Label { get; set; }
    public string? Description { get; set; }
    public string? Default { get; set; }
    public bool Required { get; set; }

    public static ParameterRow From(TemplateParameter p) => new()
    {
        Name = p.Name,
        Type = p.Type,
        Label = p.Label,
        Description = p.Description,
        Default = p.Default,
        Required = p.Required,
    };

    public bool IsBlank =>
        string.IsNullOrWhiteSpace(Name) && string.IsNullOrWhiteSpace(Label) &&
        string.IsNullOrWhiteSpace(Description) && string.IsNullOrEmpty(Default);

    public TemplateParameter ToParameter() =>
        new(Name.Trim(), Type, Label, Description, string.IsNullOrEmpty(Default) ? null : Default, Required);
}

/// <summary>Helpers shared by the template admin pages.</summary>
public static class TemplateUi
{
    /// <summary>Parameters of the rows; completely blank rows are skipped. The server validates and normalizes the rest.</summary>
    public static IReadOnlyList<TemplateParameter> ToParameters(IEnumerable<ParameterRow> rows) =>
        rows.Where(r => !r.IsBlank).Select(r => r.ToParameter()).ToList();

    /// <summary>Only the values of parameters the given version declares (the server rejects other names).</summary>
    public static Dictionary<string, string?> ValuesFor(IReadOnlyList<TemplateParameter> parameters,
        IReadOnlyDictionary<string, string?> values)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in parameters)
            if (values.TryGetValue(p.Name, out var v)) result[p.Name] = v;
        return result;
    }

    public static List<string> Errors(ValidationException ex) =>
        ex.Errors.SelectMany(e => e.Value.Select(v => $"{e.Key}: {v}")).ToList();
}
