using ArtifactServer.Application.Common;
using ArtifactServer.Application.Submissions;

namespace ArtifactServer.Web.Mcp;

public static class AuthoringGuide
{
    private const string Template = """
# ArtifactServer form authoring guide

ArtifactServer hosts arbitrary HTML forms at a public URL (/f/{slug}), captures what respondents submit,
and exposes the submissions through this MCP server and the REST API.

## How the form is rendered
- The HTML is shown inside a sandboxed iframe (sandbox="allow-scripts allow-forms allow-popups allow-modals",
  no allow-same-origin). Inline <style> and <script>, and external CSS/JS/fonts from CDNs, work.
  Cookies, localStorage and sessionStorage are NOT available (opaque origin): do not rely on them.
- A complete document (<!DOCTYPE html><html><head>...</head><body>...</body></html>) is preferred.
  Include <meta name="viewport" content="width=device-width, initial-scale=1"> for mobile.
- The iframe height follows the document height automatically; do not use fixed 100vh layouts.
- A Content-Security-Policy is injected: form-action 'none' always, and connect-src 'none' unless the
  server enables AllowFormNetworkAccess. So fetch/XHR/WebSocket calls from form code are blocked by default:
  embed option lists and data in the HTML instead of loading them at runtime. Loading scripts, styles,
  fonts and images from CDNs still works.

## How submissions are captured
- Every <form> submit is captured automatically after native HTML5 validation passed.
  The data is collected with FormData, so ONLY elements with a `name` attribute are submitted.
- Do not set `action`/`method`; they are ignored. Do not call fetch() to submit.
- Each field is stored as an array of strings: name -> [values]. Checkbox groups / <select multiple>
  share one name and produce several values. Unchecked checkboxes are absent.
- Use stable, descriptive, machine-friendly names (e.g. "email", "company_size", "topics").
  Labels (<label for>, wrapping <label>, <legend> for radio/checkbox groups, aria-label) are extracted
  and shown to whoever reads the data, so label every field.
- Use native validation (required, type="email", min/max, pattern) for validation.
- <input type="file"> is recorded only as "filename (size bytes, type)"; file contents are NOT uploaded.

## Custom JavaScript submission
- To submit computed or non-form data, add data-artifactserver="manual" to the <form> (disables auto capture)
  and call: window.ArtifactServer.submit({ field: "value", list: ["a", "b"] }).
- After the server answers, a cancelable CustomEvent "artifactserver:result" is dispatched on window with
  detail { ok: boolean, message: string }. If no listener calls event.preventDefault(), a default
  thank-you screen replaces the page (on success) or an alert is shown (on failure).

## Resuming from the latest submission (stateful forms)
- A form whose code is the only state holder (a board, a checklist, a running document) cannot reload its state:
  there is no storage and no network access. Create or update it with shareLatestSubmission=true instead.
- The public page then sets window.ArtifactServer.latest = { submittedAt: "ISO-8601", data: { field: ["values"] } }
  from the newest submission (null when there is none or the option is off). Read it on startup, e.g.
  var saved = window.ArtifactServer.latest; var board = saved && saved.data.board ? JSON.parse(saved.data.board[0]) : seed;
- Save the whole state in every submission (e.g. one JSON string field), because only the latest one is handed back.
- Another person's later save reaches open pages live: window.ArtifactServer.latest is replaced and a cancelable
  CustomEvent "artifactserver:latest" is dispatched on window with detail { latest, own } (own: this page's own save).
  Apply the new state in a listener and call event.preventDefault(); without that the page reloads the form, or
  offers a reload if the user has typed into it. Example:
  window.addEventListener('artifactserver:latest', function (e) { if (!e.detail.own) render(parse(e.detail.latest)); e.preventDefault(); });
- When the form itself is changed (HTML, title, closed, template upgrade), open pages reload on their own.
- Anyone with the fill-in link can read that submission, so do not use this for personal or confidential answers.

## Embedding in another website
- A form can be embedded in a page of an origin listed in the server setting ArtifactServer:EmbedAllowedOrigins:
  <div data-artifactserver-form="SLUG"></div><script src="BASE_URL/embed.js" async></script>
  BASE_URL is the origin of the form's fill-in URL. The iframe follows the form's height.
- The host page receives a bubbling "artifactserver:submitted" event on that element, detail { slug, ok, message }.
- The form itself needs no changes: it runs in the same sandbox and uses the same bridge as on /f/{slug}.

## Templates (reusable forms)
- create_template stores reusable form HTML as version 1. The HTML follows every rule above and may contain
  {{name}} placeholders for declared parameters (name: letters, digits, '_'; type text | number | boolean;
  optional label, description, default, required).
- instantiate_template creates a normal form from a version with per-form values: each {{name}} is replaced by the
  value, HTML-encoded, and the script receives all values as strings in window.ArtifactServer.params
  ({ name: "value" }; {} on forms not created from a template). Use placeholders in element text and quoted
  attribute values only; in <script> read window.ArtifactServer.params (booleans arrive as "true"/"false").
- update_template with html and/or parameters adds a new immutable version. Existing forms keep their version until
  upgrade_form; upgrade_form can also change only the values. A form created from a template cannot get new HTML
  through update_form; use detach_form first if it should diverge from the template.

## Forms in chat messages
- send_chat_message with formHtml (or form = a hosted form's id or slug) shows the form inside a chat message, in
  the same sandbox with the same bridge. The submission becomes the person's answer in the chat (kind "answer",
  values = field name to values) instead of a form submission, and each form message takes one answer.
- Keep chat forms short and self-contained: the frame grows with the content, window.ArtifactServer.latest is null
  and window.ArtifactServer.params is {}.

## Limits
- Max HTML size: {MaxHtml} characters. Max submission body: {MaxBody} bytes. Max {MaxFields} field names per submission.
- Public submissions are rate limited to {PerMinute} per minute per client IP.
- Field names: 1-{MaxName} characters.

## Minimal example
<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Feedback</title></head>
<body>
<form>
  <label for="name">Name</label><input id="name" name="name" required>
  <fieldset><legend>Areas of interest</legend>
    <label><input type="checkbox" name="topics" value="ai"> AI</label>
    <label><input type="checkbox" name="topics" value="web"> Web</label>
  </fieldset>
  <button type="submit">Send</button>
</form>
</body></html>
""";

    public static string Build(ArtifactServerOptions o) => Template
        .Replace("{MaxHtml}", o.MaxFormHtmlLength.ToString())
        .Replace("{MaxBody}", o.MaxSubmissionBytes.ToString())
        .Replace("{MaxFields}", o.MaxSubmissionFields.ToString())
        .Replace("{PerMinute}", o.SubmissionsPerMinutePerIp.ToString())
        .Replace("{MaxName}", SubmissionService.MaxFieldNameLength.ToString());
}