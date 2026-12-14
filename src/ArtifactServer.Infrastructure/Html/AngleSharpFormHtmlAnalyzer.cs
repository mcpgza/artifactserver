using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using ArtifactServer.Application.Forms;
using ArtifactServer.Domain.Forms;

namespace ArtifactServer.Infrastructure.Html;

/// <summary>
/// Extracts submittable fields (named input/select/textarea elements) from form HTML.
/// Fields with the same name are merged (radio groups, checkbox groups).
/// </summary>
public sealed class AngleSharpFormHtmlAnalyzer : IFormHtmlAnalyzer
{
    private static readonly HashSet<string> IgnoredInputTypes = ["submit", "button", "reset", "image"];

    public FormHtmlAnalysis Analyze(string html)
    {
        var doc = new HtmlParser().ParseDocument(html);
        var formCount = doc.QuerySelectorAll("form").Length;
        var title = doc.Title?.Trim();

        var fields = new List<Builder>();
        var byName = new Dictionary<string, Builder>(StringComparer.Ordinal);

        foreach (var el in doc.QuerySelectorAll("input[name], select[name], textarea[name]"))
        {
            var name = el.GetAttribute("name")!.Trim();
            if (name.Length == 0) continue;

            var type = el switch
            {
                IHtmlInputElement input => (input.GetAttribute("type") ?? "text").Trim().ToLowerInvariant(),
                IHtmlSelectElement => "select",
                _ => "textarea",
            };
            if (IgnoredInputTypes.Contains(type)) continue;

            if (!byName.TryGetValue(name, out var f))
            {
                f = new Builder(name, type);
                byName[name] = f;
                fields.Add(f);
            }

            f.Required |= el.HasAttribute("required");
            f.Label ??= LabelFor(doc, el, type);
            f.Count++;

            switch (el)
            {
                case IHtmlSelectElement select:
                    f.Multiple |= select.IsMultiple;
                    foreach (var o in select.Options)
                        if (!string.IsNullOrEmpty(o.Value)) f.AddOption(o.Value);
                    break;
                case IHtmlInputElement input when type is "radio" or "checkbox":
                    f.AddOption(input.GetAttribute("value") ?? "on");
                    break;
                case IHtmlInputElement input when type == "file":
                    f.Multiple |= input.IsMultiple;
                    break;
            }
        }

        return new FormHtmlAnalysis(formCount, fields.Select(f => f.Build()).ToList(), string.IsNullOrEmpty(title) ? null : title);
    }

    private static string? LabelFor(IDocument doc, IElement el, string type)
    {
        // Radio/checkbox groups: the fieldset legend describes the group; the per-option label is the option text.
        if (type is "radio" or "checkbox" && el.Closest("fieldset")?.QuerySelector("legend") is { } legend)
            return Clean(legend.TextContent);

        var id = el.GetAttribute("id");
        if (!string.IsNullOrEmpty(id) && doc.QuerySelector($"label[for=\"{CssEscape(id)}\"]") is { } byFor)
            return Clean(byFor.TextContent);
        if (el.Closest("label") is { } wrapping)
            return Clean(wrapping.TextContent);
        return Clean(el.GetAttribute("aria-label")) ?? Clean(el.GetAttribute("placeholder"));
    }

    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var collapsed = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('*', ':', ' ');
        return collapsed.Length == 0 ? null : collapsed.Length > 300 ? collapsed[..300] : collapsed;
    }

    private static string CssEscape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private sealed class Builder(string name, string type)
    {
        private readonly List<string> _options = [];
        public string? Label;
        public bool Required;
        public bool Multiple;
        public int Count;

        public void AddOption(string value) { if (!_options.Contains(value)) _options.Add(value); }

        public FormField Build() => new(name, type, Label, Required, Multiple || (type == "checkbox" && Count > 1), _options);
    }
}
