using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using ArtifactServer.Domain.Templates;

namespace ArtifactServer.Application.Templates;

/// <summary>
/// Template parameters: declaration rules, value resolution and placeholder substitution.
/// A placeholder is <c>{{name}}</c> (spaces inside the braces allowed). Only placeholders of declared parameters are
/// replaced; any other <c>{{...}}</c> text is left alone, so templates may contain other brace syntax.
/// Values are HTML-encoded, which is right for element text and quoted attribute values. Inside &lt;script&gt; read
/// <c>window.ArtifactServer.params</c> instead.
/// </summary>
public static partial class TemplateRenderer
{
    public const int MaxParameters = 50;
    public const int MaxNameLength = 64;
    public const int MaxLabelLength = 200;
    public const int MaxDescriptionLength = 500;
    public const int MaxValueLength = 2000;

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"\{\{\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}\}")]
    private static partial Regex PlaceholderPattern();

    /// <summary>Names inside <c>{{...}}</c> placeholders, in order of first appearance.</summary>
    public static IReadOnlyList<string> Placeholders(string html) =>
        PlaceholderPattern().Matches(html).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Replaces the placeholders of the given parameters with their HTML-encoded values.</summary>
    public static string Render(string html, IReadOnlyDictionary<string, string> values) =>
        PlaceholderPattern().Replace(html, m =>
            values.TryGetValue(m.Groups[1].Value, out var v) ? WebUtility.HtmlEncode(v) : m.Value);

    /// <summary>
    /// Checks and normalizes parameter declarations (trimmed text, lowercase type, empty strings to null).
    /// Errors go to <paramref name="errors"/> under the "parameters" key.
    /// </summary>
    public static List<TemplateParameter> NormalizeDeclarations(IReadOnlyList<TemplateParameter>? declared,
        Dictionary<string, string[]> errors)
    {
        var problems = new List<string>();
        var result = new List<TemplateParameter>();
        if (declared is null) return result;
        if (declared.Count > MaxParameters) problems.Add($"At most {MaxParameters} parameters are allowed.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in declared)
        {
            var name = p.Name?.Trim() ?? "";
            if (name.Length == 0 || name.Length > MaxNameLength || !NamePattern().IsMatch(name))
            {
                problems.Add($"'{name}': a name starts with a letter or '_' and contains only letters, digits and '_' (max {MaxNameLength}).");
                continue;
            }
            if (!seen.Add(name)) { problems.Add($"'{name}': declared more than once (names are case-insensitive)."); continue; }

            var type = string.IsNullOrWhiteSpace(p.Type) ? TemplateParameterTypes.Text : p.Type.Trim().ToLowerInvariant();
            if (!TemplateParameterTypes.All.Contains(type))
            {
                problems.Add($"'{name}': type must be one of {string.Join(", ", TemplateParameterTypes.All)}.");
                continue;
            }

            var label = Blank(p.Label);
            var description = Blank(p.Description);
            if (label?.Length > MaxLabelLength) problems.Add($"'{name}': label is longer than {MaxLabelLength} characters.");
            if (description?.Length > MaxDescriptionLength) problems.Add($"'{name}': description is longer than {MaxDescriptionLength} characters.");

            string? @default = null;
            if (!string.IsNullOrEmpty(p.Default))
            {
                if (CheckValue(type, p.Default, out var normalized) is { } error) problems.Add($"'{name}': default {error}");
                else @default = normalized;
            }

            result.Add(new TemplateParameter(name, type, label, description, @default, p.Required));
        }

        if (problems.Count > 0) errors["parameters"] = [.. problems];
        return result;
    }

    /// <summary>
    /// Values for every declared parameter: the given value, else the default, else empty. Given names that are not
    /// declared, invalid values and missing required values are errors (key "parameters").
    /// </summary>
    public static Dictionary<string, string> ResolveValues(IReadOnlyList<TemplateParameter> declared,
        IReadOnlyDictionary<string, string?>? given, Dictionary<string, string[]> errors)
    {
        var problems = new List<string>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var byName = declared.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var supplied = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, value) in given ?? new Dictionary<string, string?>())
        {
            if (!byName.ContainsKey(key.Trim())) problems.Add($"'{key}' is not a parameter of this template version.");
            else supplied[key.Trim()] = value;
        }

        foreach (var p in declared)
        {
            var value = supplied.TryGetValue(p.Name, out var v) && !string.IsNullOrEmpty(v) ? v : p.Default ?? "";
            if (value.Length > 0)
            {
                if (CheckValue(p.Type, value, out var normalized) is { } error) { problems.Add($"'{p.Name}': {error}"); continue; }
                value = normalized;
            }
            if (p.Required && value.Length == 0) { problems.Add($"'{p.Name}' is required."); continue; }
            values[p.Name] = value;
        }

        if (problems.Count > 0) errors["parameters"] = [.. problems];
        return values;
    }

    private static string? CheckValue(string type, string value, out string normalized)
    {
        normalized = value;
        if (value.Length > MaxValueLength) return $"is longer than {MaxValueLength} characters.";
        switch (type)
        {
            case TemplateParameterTypes.Number:
                if (!decimal.TryParse(value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
                    return "must be a number (e.g. 12 or 3.5).";
                normalized = number.ToString(CultureInfo.InvariantCulture);
                return null;
            case TemplateParameterTypes.Boolean:
                if (!bool.TryParse(value.Trim(), out var flag)) return "must be true or false.";
                normalized = flag ? "true" : "false";
                return null;
            default:
                return null;
        }
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
