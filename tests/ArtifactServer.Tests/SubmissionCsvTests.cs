using ArtifactServer.Application.Submissions;

namespace ArtifactServer.Tests;

public class SubmissionCsvTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("line\nbreak", "\"line\nbreak\"")]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
    [InlineData("-5", "'-5")]
    public void Csv_quotes_and_neutralizes_formulas(string input, string expected) =>
        Assert.Equal(expected, SubmissionService.Csv(input));

    [Fact]
    public void OrderedColumns_keeps_detected_order_then_appends_unknown_keys()
    {
        var columns = SubmissionService.OrderedColumns(["name", "email"], [["email", "extra"], ["name", "other", "extra"]]);
        Assert.Equal(["name", "email", "extra", "other"], columns);
    }
}
