namespace ArtifactServer.Domain.Templates;

/// <summary>
/// A value a template expects from each instance. The template HTML refers to it as <c>{{Name}}</c>; the instance's
/// value replaces the placeholder (HTML-encoded) and the form script also receives it in
/// <c>window.ArtifactServer.params</c>.
/// </summary>
/// <param name="Name">Identifier: a letter or '_', then letters, digits or '_' (max 64).</param>
/// <param name="Type">One of <see cref="TemplateParameterTypes"/>.</param>
/// <param name="Label">Human-readable name shown when instantiating.</param>
/// <param name="Description">Help text shown when instantiating.</param>
/// <param name="Default">Used when an instance gives no value. Must be valid for the type.</param>
/// <param name="Required">An instance must end up with a non-empty value (given or default).</param>
public sealed record TemplateParameter(
    string Name,
    string Type = TemplateParameterTypes.Text,
    string? Label = null,
    string? Description = null,
    string? Default = null,
    bool Required = false);

public static class TemplateParameterTypes
{
    public const string Text = "text";
    public const string Number = "number";
    public const string Boolean = "boolean";

    public static readonly IReadOnlyList<string> All = [Text, Number, Boolean];
}
