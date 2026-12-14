using ArtifactServer.Infrastructure.Html;

namespace ArtifactServer.Tests;

public class FormHtmlAnalyzerTests
{
    private const string Html = """
        <!DOCTYPE html><html><head><title>Event registration</title></head><body>
        <form>
          <label for="name">Full name *</label><input id="name" name="name" required>
          <label>E-mail <input type="email" name="email"></label>
          <input name="phone" placeholder="Phone number">
          <fieldset><legend>Which days?</legend>
            <label><input type="checkbox" name="days" value="mon"> Monday</label>
            <label><input type="checkbox" name="days" value="tue"> Tuesday</label>
          </fieldset>
          <fieldset><legend>Meals</legend>
            <label><input type="radio" name="meal" value="veg" required> Vegetarian</label>
            <label><input type="radio" name="meal" value="std"> Standard</label>
          </fieldset>
          <select name="size"><option value="">Choose</option><option value="s">S</option><option value="m">M</option></select>
          <textarea name="note" aria-label="Note"></textarea>
          <input type="hidden" name="source" value="claude">
          <button type="submit" name="go">Send</button>
          <input type="submit" name="also_ignored">
          <input id="nameless">
        </form></body></html>
        """;

    private readonly ArtifactServer.Application.Forms.FormHtmlAnalysis _result = new AngleSharpFormHtmlAnalyzer().Analyze(Html);

    [Fact]
    public void Counts_forms_and_reads_title()
    {
        Assert.Equal(1, _result.FormCount);
        Assert.Equal("Event registration", _result.DocumentTitle);
    }

    [Fact]
    public void Extracts_named_fields_in_document_order_without_buttons()
    {
        Assert.Equal(["name", "email", "phone", "days", "meal", "size", "note", "source"], _result.Fields.Select(f => f.Name));
    }

    [Fact]
    public void Resolves_labels_from_for_wrapping_placeholder_legend_and_aria()
    {
        var labels = _result.Fields.ToDictionary(f => f.Name, f => f.Label);
        Assert.Equal("Full name", labels["name"]);
        Assert.Equal("E-mail", labels["email"]);
        Assert.Equal("Phone number", labels["phone"]);
        Assert.Equal("Which days?", labels["days"]);
        Assert.Equal("Note", labels["note"]);
    }

    [Fact]
    public void Merges_groups_and_collects_options()
    {
        var days = _result.Fields.Single(f => f.Name == "days");
        Assert.True(days.Multiple);
        Assert.Equal(["mon", "tue"], days.Options);

        var meal = _result.Fields.Single(f => f.Name == "meal");
        Assert.True(meal.Required);
        Assert.False(meal.Multiple);
        Assert.Equal(["veg", "std"], meal.Options);

        Assert.Equal(["s", "m"], _result.Fields.Single(f => f.Name == "size").Options);
    }

    [Fact]
    public void Reports_zero_forms_for_html_without_form() =>
        Assert.Equal(0, new AngleSharpFormHtmlAnalyzer().Analyze("<p>no form</p>").FormCount);
}
