using ArtifactServer.Application.Templates;
using ArtifactServer.Domain.Templates;

namespace ArtifactServer.Tests;

public class TemplateRendererTests
{
    [Fact]
    public void Render_replaces_declared_placeholders_html_encoded_and_leaves_others()
    {
        var html = "<h1>{{ title }}</h1><input value=\"{{title}}\"><p>{{unknown}} {{ Title }}</p>";
        var result = TemplateRenderer.Render(html, new Dictionary<string, string> { ["title"] = "<b>\"A&B\"</b>" });

        Assert.Equal("<h1>&lt;b&gt;&quot;A&amp;B&quot;&lt;/b&gt;</h1><input value=\"&lt;b&gt;&quot;A&amp;B&quot;&lt;/b&gt;\">" +
                     "<p>{{unknown}} {{ Title }}</p>", result);
    }

    [Fact]
    public void Placeholders_are_listed_once_in_order()
    {
        Assert.Equal(["b", "a"], TemplateRenderer.Placeholders("{{b}} {{ a }} {{b}} {{ 1x }}"));
    }

    [Fact]
    public void Declarations_are_normalized()
    {
        var errors = new Dictionary<string, string[]>();
        var result = TemplateRenderer.NormalizeDeclarations(
            [new(" event ", " NUMBER ", "  ", null, " 3.50 "), new("flag", "", Default: "True")], errors);

        Assert.Empty(errors);
        Assert.Equal(new TemplateParameter("event", "number", null, null, "3.50"), result[0]);
        Assert.Equal(new TemplateParameter("flag", "text", Default: "True"), result[1]);
    }

    [Theory]
    [InlineData("1bad", "text", null)]
    [InlineData("with-dash", "text", null)]
    [InlineData("ok", "date", null)]
    [InlineData("ok", "number", "abc")]
    [InlineData("ok", "boolean", "yes")]
    public void Invalid_declarations_are_rejected(string name, string type, string? @default)
    {
        var errors = new Dictionary<string, string[]>();
        TemplateRenderer.NormalizeDeclarations([new(name, type, Default: @default)], errors);
        Assert.True(errors.ContainsKey("parameters"));
    }

    [Fact]
    public void Duplicate_names_differing_in_case_are_rejected()
    {
        var errors = new Dictionary<string, string[]>();
        TemplateRenderer.NormalizeDeclarations([new("name"), new("Name")], errors);
        Assert.Contains("declared more than once", errors["parameters"][0]);
    }

    [Fact]
    public void Values_use_given_then_default_then_empty_and_normalize_types()
    {
        TemplateParameter[] declared =
        [
            new("city", Default: "Pécs"), new("seats", "number"), new("open", "boolean", Default: "false"), new("note"),
        ];
        var errors = new Dictionary<string, string[]>();
        var values = TemplateRenderer.ResolveValues(declared,
            new Dictionary<string, string?> { ["SEATS"] = " 12.0 ", ["open"] = "TRUE" }, errors);

        Assert.Empty(errors);
        Assert.Equal(new Dictionary<string, string> { ["city"] = "Pécs", ["seats"] = "12.0", ["open"] = "true", ["note"] = "" }, values);
    }

    [Fact]
    public void Missing_required_unknown_and_invalid_values_are_errors()
    {
        TemplateParameter[] declared = [new("name", Required: true), new("count", "number")];
        var errors = new Dictionary<string, string[]>();
        TemplateRenderer.ResolveValues(declared, new Dictionary<string, string?> { ["count"] = "many", ["extra"] = "x" }, errors);

        var problems = errors["parameters"];
        Assert.Contains(problems, p => p.Contains("'extra' is not a parameter"));
        Assert.Contains(problems, p => p.Contains("'name' is required"));
        Assert.Contains(problems, p => p.Contains("'count': must be a number"));
    }
}
