namespace ArtifactServer.Application.Common;

public sealed class ArtifactServerOptions
{
    public const string SectionName = "ArtifactServer";

    /// <summary>Absolute base URL used to build public fill-in links (e.g. https://forms.example.com). Empty = derive from the current request.</summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>
    /// Database engine for ConnectionStrings:ArtifactServer: Postgres (default) or Sqlite (e.g. "Data Source=artifactserver.db";
    /// a relative path is resolved against the app directory). Read by the infrastructure at startup.
    /// </summary>
    public string DatabaseProvider { get; set; } = "Postgres";

    /// <summary>API keys accepted by the REST API, the MCP endpoint and the admin login.</summary>
    public List<string> ApiKeys { get; set; } = [];

    /// <summary>Maximum size of an uploaded form HTML document, in characters.</summary>
    public int MaxFormHtmlLength { get; set; } = 2_000_000;

    /// <summary>Maximum request body size of a public submission, in bytes.</summary>
    public int MaxSubmissionBytes { get; set; } = 1_000_000;

    /// <summary>Maximum number of distinct field names in one submission.</summary>
    public int MaxSubmissionFields { get; set; } = 500;

    /// <summary>
    /// Allow fetch/XHR/WebSocket from form code (CSP connect-src). Off by default so form scripts cannot
    /// send answers to third-party servers; turn on only if trusted forms need to load data at runtime.
    /// </summary>
    public bool AllowFormNetworkAccess { get; set; }

    /// <summary>
    /// Origins (scheme://host[:port]) whose pages may embed forms through /embed/{slug} and /embed.js.
    /// "*" = any website. Empty = only this server itself may frame the embed page.
    /// </summary>
    public List<string> EmbedAllowedOrigins { get; set; } = [];

    /// <summary>Public submissions allowed per client IP per minute.</summary>
    public int SubmissionsPerMinutePerIp { get; set; } = 30;

    /// <summary>HTTP endpoints notified (POST, JSON) after every accepted submission.</summary>
    public List<WebhookOptions> Webhooks { get; set; } = [];

    /// <summary>Timeout of one webhook HTTP attempt, in seconds.</summary>
    public int WebhookTimeoutSeconds { get; set; } = 10;

    /// <summary>Total delivery attempts per webhook and submission (first try included).</summary>
    public int WebhookMaxAttempts { get; set; } = 4;

    /// <summary>
    /// Maximum number of open live-update streams of public form pages (server-sent events) at the same time; further
    /// pages get 503 and retry later. 0 turns live updates of public pages off.
    /// </summary>
    public int LiveUpdatesMaxConnections { get; set; } = 1000;

    /// <summary>Lease length of a resource lock when the caller gives none, in seconds.</summary>
    public int LockDefaultTtlSeconds { get; set; } = 300;

    /// <summary>Longest lease a caller may request for a resource lock (acquire or renew), in seconds.</summary>
    public int LockMaxTtlSeconds { get; set; } = 86_400;

    /// <summary>Longest text of one chat message (agent Markdown or human text), in characters.</summary>
    public int MaxChatMessageLength { get; set; } = 100_000;

    /// <summary>Largest file attached to a chat message, in bytes. Files are stored in the database.</summary>
    public int MaxChatAttachmentBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>Most files attached to one chat message.</summary>
    public int MaxChatAttachmentsPerMessage { get; set; } = 5;

    /// <summary>
    /// Longest time one request for new chat messages waits (long poll), in seconds. Kept below common proxy read
    /// timeouts; clients that want to wait longer repeat the request (the CLI does).
    /// </summary>
    public int ChatMaxWaitSeconds { get; set; } = 30;
}

public sealed class WebhookOptions
{
    /// <summary>Absolute http(s) URL that receives the POST.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// Optional shared secret. When set, each request carries
    /// <c>X-ArtifactServer-Signature: sha256=&lt;hex HMAC-SHA256 of "{timestamp}.{body}"&gt;</c>.
    /// </summary>
    public string? Secret { get; set; }

    /// <summary>
    /// Include the submitted answers in the payload. Off by default: respondent data then stays on this
    /// server and the receiver gets only the form, the submission id and links.
    /// </summary>
    public bool IncludeData { get; set; }

    /// <summary>Form slugs or ids this webhook is limited to. Empty = every form.</summary>
    public List<string> Forms { get; set; } = [];

    /// <summary>Body format. <see cref="WebhookFormat.ClaudeRoutine"/> fires a Claude Code routine (scheduled task).</summary>
    public WebhookFormat Format { get; set; } = WebhookFormat.Default;

    /// <summary>Sent as <c>Authorization: Bearer {token}</c>. For a Claude routine: its <c>sk-ant-oat01-…</c> API-trigger token.</summary>
    public string? BearerToken { get; set; }

    /// <summary>Extra request headers. Override the format's defaults (e.g. <c>anthropic-version</c>) when the names match.</summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Matches(Guid formId, string formSlug) =>
        Forms.Count == 0 || Forms.Any(f =>
            string.Equals(f?.Trim(), formSlug, StringComparison.OrdinalIgnoreCase) ||
            (Guid.TryParse(f, out var id) && id == formId));
}

public enum WebhookFormat
{
    /// <summary>ArtifactServer JSON event (<c>event</c>, <c>form</c>, <c>submission</c>, ...).</summary>
    Default,

    /// <summary>
    /// Claude Code routine API trigger: body <c>{"text": "..."}</c> carrying the event JSON as text.
    /// Each accepted call starts a new cloud session and the endpoint has no idempotency key, so only
    /// responses that the docs say to retry (429, 500, 503) are retried; timeouts and network errors are not.
    /// </summary>
    ClaudeRoutine,
}
