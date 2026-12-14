using ArtifactServer.Application.Forms;

namespace ArtifactServer.Tests;

public class FormDocumentBuilderTests
{
    private const string Marker = "<script data-artifactserver-bridge>";
    private const string Prelude = "<meta http-equiv=\"Content-Security-Policy\"";

    [Fact]
    public void Injects_bridge_at_start_of_head()
    {
        var result = FormDocumentBuilder.Build("<!DOCTYPE html><html><head><title>x</title></head><body><form></form></body></html>");
        Assert.Contains("<head>" + Prelude, result.Replace("\r", "").Replace("\n", ""));
        Assert.True(result.IndexOf(Marker, StringComparison.Ordinal) < result.IndexOf("<title>", StringComparison.Ordinal));
    }

    [Fact]
    public void Does_not_mistake_header_element_for_head()
    {
        var result = FormDocumentBuilder.Build("<header>Header</header><form></form>");
        Assert.StartsWith(Prelude, result);
    }

    [Fact]
    public void Adds_head_when_only_html_tag_exists()
    {
        var result = FormDocumentBuilder.Build("<html lang=\"en\"><body><form></form></body></html>");
        Assert.StartsWith("<html lang=\"en\"><head>", result);
    }

    [Fact]
    public void Handles_head_with_attributes()
    {
        var result = FormDocumentBuilder.Build("<html><head data-x=\"1\"><meta charset=\"utf-8\"></head><body></body></html>");
        Assert.Contains("<head data-x=\"1\">" + Prelude, result.Replace("\r", "").Replace("\n", ""));
    }
}

public class FormDocumentBuilderCspTests
{
    [Fact]
    public void Injects_csp_before_bridge_blocking_form_action_and_connect_by_default()
    {
        var result = FormDocumentBuilder.Build("<html><head></head><body><form></form></body></html>");
        Assert.Contains("<head><meta http-equiv=\"Content-Security-Policy\" content=\"form-action 'none'; connect-src 'none'\"><script data-artifactserver-bridge>", result);
    }

    [Fact]
    public void AllowNetwork_keeps_form_action_but_drops_connect_src()
    {
        var result = FormDocumentBuilder.Build("<form></form>", allowNetwork: true);
        Assert.StartsWith("<meta http-equiv=\"Content-Security-Policy\" content=\"form-action 'none'\">", result);
        Assert.DoesNotContain("connect-src", result);
    }
}

public class FormDocumentBuilderLatestTests
{
    [Fact]
    public void Latest_is_null_when_not_shared()
    {
        var result = FormDocumentBuilder.Build("<form></form>");
        Assert.Contains("latest: null, params: {} };", result);
        Assert.DoesNotContain("__LATEST__", result);
        Assert.DoesNotContain("__PARAMS__", result);
    }

    [Fact]
    public void Latest_submission_is_embedded_as_json()
    {
        var latest = new LatestSubmissionDto(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero),
            new Dictionary<string, string[]> { ["board"] = ["{\"tasks\":[]}"], ["tags"] = ["a", "b"] });
        var result = FormDocumentBuilder.Build("<form></form>", latest: latest);
        // The default encoder escapes " inside string values as \u0022; JSON.parse restores it.
        var start = result.IndexOf("latest: ", StringComparison.Ordinal);
        var end = result.IndexOf(", params: ", start, StringComparison.Ordinal);
        Assert.Equal(@"latest: {""submittedAt"":""2026-12-09T10:00:00+00:00"",""data"":{""board"":[""{\u0022tasks\u0022:[]}""],""tags"":[""a"",""b""]}}", result[start..end]);
    }

    [Fact]
    public void Respondent_text_cannot_close_the_bridge_script()
    {
        var latest = new LatestSubmissionDto(DateTimeOffset.UnixEpoch,
            new Dictionary<string, string[]> { ["x"] = ["</script><script>alert(1)</script>", "\u2028&"] });
        var result = FormDocumentBuilder.Build("<form></form>", latest: latest);
        var bridgeEnd = result.IndexOf("</script>", StringComparison.OrdinalIgnoreCase);
        Assert.True(bridgeEnd > result.IndexOf("latest:", StringComparison.Ordinal), "the bridge must end after the embedded data");
        Assert.DoesNotContain("<script>alert", result);
        Assert.Contains(@"\u003C/script\u003E\u003Cscript\u003Ealert(1)", result);
        Assert.Contains(@"\u2028\u0026", result);
    }

    [Fact]
    public void Template_parameters_are_embedded_escaped_and_not_substituted_twice()
    {
        var latest = new LatestSubmissionDto(DateTimeOffset.UnixEpoch, new Dictionary<string, string[]> { ["x"] = ["__PARAMS__"] });
        var result = FormDocumentBuilder.Build("<form></form>", latest: latest,
            parameters: new Dictionary<string, string> { ["title"] = "</script>\"x\"" });

        Assert.Contains(@"params: {""title"":""\u003C/script\u003E\u0022x\u0022""} };", result);
        Assert.Contains(@"""x"":[""__PARAMS__""]", result);
    }
}
