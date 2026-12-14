using System.Text.Json;
using System.Text.RegularExpressions;

namespace ArtifactServer.Application.Forms;

/// <summary>
/// Prepares stored form HTML for rendering inside the sandboxed iframe on the public fill-in page:
/// injects the bridge script that captures submissions and reports them to the parent page via postMessage.
/// </summary>
public static class FormDocumentBuilder
{
    public const string MessagePrefix = "artifactserver:";

    // Contract for form authors (also documented in docs/form-authoring.md and the MCP authoring guide):
    //  - Every <form> submit is captured automatically (after native HTML5 validation passed), unless the
    //    form has data-artifactserver="manual".
    //  - Custom JS can send arbitrary data with window.ArtifactServer.submit({ name: value | [values] }).
    //  - After the server answers, a "artifactserver:result" CustomEvent is dispatched on window with
    //    detail { ok, message }. If no listener calls preventDefault(), a default thank-you screen is shown.
    //  - File inputs are recorded as "name (size bytes, type)"; file contents are not uploaded.
    //  - window.ArtifactServer.latest is { submittedAt, data } of the latest submission when the form shares it
    //    (Form.ShareLatestSubmission), otherwise null.
    //  - window.ArtifactServer.params is { name: value } of a form created from a template (string values), otherwise {}.
    //  - Live updates: when the shared latest submission changes (another respondent saved), window.ArtifactServer.latest
    //    is replaced and a cancelable "artifactserver:latest" CustomEvent is dispatched on window with detail
    //    { latest, own } (own: this frame's own submission). A listener that applies the new state calls
    //    preventDefault(); otherwise the page reloads the form, or, if the user has typed into it, offers a reload.
    private const string BridgeScript = """
<script data-artifactserver-bridge>
(function () {
  'use strict';
  var P = 'artifactserver:';
  var pending = false;
  var dirty = false;
  function post(msg) { parent.postMessage(msg, '*'); }
  function normalize(data) {
    var out = {};
    Object.keys(data || {}).forEach(function (k) {
      var v = data[k];
      if (v === undefined || v === null) return;
      out[k] = (Array.isArray(v) ? v : [v]).map(function (x) { return x === null || x === undefined ? '' : String(x); });
    });
    return out;
  }
  function fromForm(form, submitter) {
    var fd;
    try { fd = new FormData(form, submitter || undefined); } catch (e) { fd = new FormData(form); }
    var out = {};
    fd.forEach(function (value, key) {
      var v = (typeof File !== 'undefined' && value instanceof File)
        ? (value.name ? value.name + ' (' + value.size + ' bytes, ' + (value.type || 'unknown') + ')' : '')
        : String(value);
      (out[key] = out[key] || []).push(v);
    });
    return out;
  }
  function send(fields) {
    if (pending) return false;
    if (!Object.keys(fields).length) { alert('The form is empty.'); return false; }
    pending = true;
    post({ type: P + 'submit', fields: fields });
    return true;
  }
  window.ArtifactServer = { submit: function (data) { return send(normalize(data)); }, latest: __LATEST__, params: __PARAMS__ };
  window.addEventListener('submit', function (e) {
    var form = e.target;
    if (!(form instanceof HTMLFormElement) || form.getAttribute('data-artifactserver') === 'manual') return;
    e.preventDefault();
    send(fromForm(form, e.submitter));
  }, true);
  var nativeSubmit = HTMLFormElement.prototype.submit;
  HTMLFormElement.prototype.submit = function () {
    if (this.getAttribute('data-artifactserver') === 'manual') return nativeSubmit.call(this);
    send(fromForm(this));
  };
  // Unsaved user input: the parent page does not reload the form under the user's hands while this is set.
  function setDirty(value) {
    if (dirty === value) return;
    dirty = value;
    post({ type: P + 'dirty', dirty: value });
  }
  function onInput(e) { if (e.isTrusted) setDirty(true); }
  window.addEventListener('input', onInput, true);
  window.addEventListener('change', onInput, true);
  window.addEventListener('message', function (e) {
    if (e.source !== parent || !e.data) return;
    if (e.data.type === P + 'latest') {
      window.ArtifactServer.latest = e.data.latest || null;
      var lev = new CustomEvent(P + 'latest', { detail: { latest: window.ArtifactServer.latest, own: !!e.data.own }, cancelable: true });
      if (window.dispatchEvent(lev) && !e.data.own) post({ type: P + 'reload' });
      return;
    }
    if (e.data.type !== P + 'result') return;
    pending = false;
    if (e.data.ok) setDirty(false);
    var ev = new CustomEvent(P + 'result', { detail: { ok: !!e.data.ok, message: e.data.message || '' }, cancelable: true });
    if (!window.dispatchEvent(ev)) return;
    if (e.data.ok) {
      document.body.innerHTML = '<div style="font-family:system-ui,sans-serif;max-width:40rem;margin:4rem auto;padding:2rem;text-align:center">'
        + '<h2 style="margin:0 0 .5rem">Thank you!</h2><p style="margin:0;color:#555">Your response has been recorded.</p></div>';
    } else {
      alert(e.data.message || 'Submission failed.');
    }
  });
  function reportHeight() {
    // The <html> box height is the content height; scrollHeight would never drop below the frame's viewport,
    // so the frame could grow but never shrink.
    var h = Math.ceil(document.documentElement.getBoundingClientRect().height);
    post({ type: P + 'height', height: h });
  }
  window.addEventListener('load', reportHeight);
  if (typeof ResizeObserver !== 'undefined') {
    var ro = new ResizeObserver(reportHeight);
    ro.observe(document.documentElement);
    if (document.body) ro.observe(document.body);
    else document.addEventListener('DOMContentLoaded', function () { ro.observe(document.body); });
  }
  post({ type: P + 'ready' });
})();
</script>
""";

    /// <summary>
    /// Returns the HTML with a CSP meta tag and the bridge script inserted (at the start of head, or at the start of the document).
    /// The CSP blocks native form navigation to any URL (form-action) and, unless <paramref name="allowNetwork"/> is set,
    /// fetch/XHR/WebSocket/beacon requests (connect-src), so form code cannot send answers to third-party servers that way.
    /// It does not cover every channel (e.g. image URLs), so only host forms from trusted sources.
    /// </summary>
    public static string Build(string html, bool allowNetwork = false, LatestSubmissionDto? latest = null,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        var policy = allowNetwork ? "form-action 'none'" : "form-action 'none'; connect-src 'none'";
        var prelude = $"<meta http-equiv=\"Content-Security-Policy\" content=\"{policy}\">"
                      + FillBridge(latest, parameters);
        // Insert as early as possible so the submit listener is registered before the form's own scripts run.
        var head = EndOfOpeningTag(html, "head");
        if (head >= 0) return html.Insert(head, prelude);
        var root = EndOfOpeningTag(html, "html");
        if (root >= 0) return html.Insert(root, "<head>" + prelude + "</head>");
        return prelude + html;
    }

    /// <summary>
    /// Bridge script with its data. Both markers are replaced in one pass, so a value that happens to contain the other
    /// marker text is never substituted again.
    /// </summary>
    private static string FillBridge(LatestSubmissionDto? latest, IReadOnlyDictionary<string, string>? parameters) =>
        Regex.Replace(BridgeScript, "__LATEST__|__PARAMS__", m => m.Value == "__LATEST__"
            ? LatestJson(latest)
            : JsonSerializer.Serialize(parameters ?? new Dictionary<string, string>()));

    /// <summary>
    /// JSON literal for the bridge script (parameters are serialized the same way). The default System.Text.Json encoder escapes &lt;, &gt;, &amp;, quotes and
    /// non-ASCII characters as \uXXXX, so respondent text cannot close the script element ("&lt;/script&gt;").
    /// </summary>
    private static string LatestJson(LatestSubmissionDto? latest) => latest is null
        ? "null"
        : JsonSerializer.Serialize(new { submittedAt = latest.SubmittedAt, data = latest.Data });

    /// <summary>Index just after the first opening tag with exactly this name (so "head" does not match "header"), or -1.</summary>
    private static int EndOfOpeningTag(string html, string tag)
    {
        for (var i = html.IndexOf("<" + tag, StringComparison.OrdinalIgnoreCase); i >= 0;
             i = html.IndexOf("<" + tag, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var after = i + 1 + tag.Length;
            if (after < html.Length && (html[after] == '>' || char.IsWhiteSpace(html[after])))
            {
                var close = html.IndexOf('>', after);
                return close >= 0 ? close + 1 : -1;
            }
        }
        return -1;
    }
}
