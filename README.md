# ArtifactServer

Publishes HTML forms generated with Claude (or anything else), collects responses, and returns them to Claude
through an MCP server and a REST API. .NET 10, Blazor (Interactive Server + static SSR), clean architecture, PostgreSQL.

## Architecture

```
src/
  ArtifactServer.Domain          Entities: Form, Submission, FormField. No dependencies.
  ArtifactServer.Application     Use cases (FormService, SubmissionService), DTOs, ports
                                (IFormRepository, ISubmissionRepository, IFormHtmlAnalyzer, IPublicUrlProvider,
                                ISubmissionNotifier), slug generation, bridge script injection, CSV export.
  ArtifactServer.Infrastructure  EF Core + Npgsql (jsonb), repositories, migrations, AngleSharp HTML analyzer,
                                webhook queue and sender (background service).
  ArtifactServer.Web             Blazor UI, REST endpoints, MCP server (/mcp), API key + cookie auth.
tests/
  ArtifactServer.Tests           xUnit: slug, bridge injection, HTML analysis, CSV, webhook, resource lock.
```

Dependency direction: Web → Infrastructure → Application → Domain (Web also uses Application directly).

### How form filling works

1. The form HTML is stored unchanged (`forms.html`). On upload, AngleSharp extracts the fields
   (name, type, label, required, options) into the `forms.fields` jsonb column. This helps interpret the data but
   does not restrict submissions.
2. The `/f/{slug}` page renders the HTML in a sandboxed iframe (`srcdoc`,
   `sandbox="allow-scripts allow-forms allow-popups allow-modals"`, **no** `allow-same-origin`). The form
   code runs in an opaque origin, so it cannot access the host page, its cookies or its storage.
3. The bridge script injected into the iframe (`FormDocumentBuilder`) intercepts the `submit` event (after native
   HTML5 validation) and the `form.submit()` call, builds a `{name: [values]}` object from `FormData`, and
   passes it to the parent page via `postMessage`.
4. The parent page (`wwwroot/js/form-frame.js`) accepts messages only from its own iframes, POSTs the data to the
   `/api/public/forms/{slug}/submissions` endpoint, and sends the result back to the iframe (thank-you screen
   or error message). The iframe height adjusts automatically to the content.
5. The response is stored in the `submissions.data` jsonb column.

The form authoring rules (field names, `data-artifactserver="manual"`, `window.ArtifactServer.submit(...)`,
`artifactserver:result` event, limits) are returned by the MCP `get_authoring_guide` tool
(REST: `GET /api/authoring-guide`); Claude works from these.

## Setup

Prerequisites: .NET SDK 10+ (net10.0 target), and PostgreSQL or SQLite (see [Database](#database)).

```powershell
dotnet user-secrets set "ConnectionStrings:ArtifactServer" "Host=localhost;Port=5432;Database=artifactserver;Username=postgres;Password=<password>" --project src/ArtifactServer.Web
```

```powershell
dotnet user-secrets set "ArtifactServer:ApiKeys:0" "<long random key>" --project src/ArtifactServer.Web
```

```powershell
dotnet run --project src/ArtifactServer.Web
```

On startup, migrations run automatically (`ArtifactServer:ApplyMigrationsOnStartup`, default true),
and the database is created if the user has permission to do so. Admin UI: `http://localhost:5225/admin`,
sign in with the API key.

### Database

`ArtifactServer:DatabaseProvider` selects the engine for `ConnectionStrings:ArtifactServer`:

| Provider | Connection string | Notes |
|---|---|---|
| `Postgres` (default) | `Host=...;Database=...;Username=...;Password=...` | Used by the Docker deployment. Several app processes may share the database (live updates stay per process). |
| `Sqlite` | `Data Source=C:\data\artifactserver.db` | A single file, no database server. A relative path is resolved against the app directory. |

How SQLite behaves:
- The file and its tables are created on startup, and the file is switched to WAL journaling.
- SQLite allows one writer at a time; readers do not block it. This suits one app instance with moderate
  submission traffic.
- Each provider has its own migrations: `Persistence/Migrations` (PostgreSQL) and `Persistence/SqliteMigrations`.
  A model change needs a migration for both:

```powershell
dotnet ef migrations add <Name> --context AppDbContext --project src/ArtifactServer.Infrastructure
```

```powershell
dotnet ef migrations add <Name> --context SqliteAppDbContext --output-dir Persistence/SqliteMigrations --project src/ArtifactServer.Infrastructure
```

There is no data migration between the two providers.

### Configuration (`ArtifactServer` section)

| Key | Default | Meaning |
|---|---|---|
| `DatabaseProvider` | `Postgres` | `Postgres` or `Sqlite`, see [Database](#database). |
| `PublicBaseUrl` | empty | Absolute base of the fill links (e.g. `https://forms.example.com`). If empty, derived from the request host. |
| `ApiKeys` | `[]` | Accepted keys (REST, MCP, admin sign-in). With no keys, every protected request is rejected. |
| `ApplyMigrationsOnStartup` | `true` | Run EF migrations on startup. |
| `MaxFormHtmlLength` | 2 000 000 | Max. length of form HTML (characters). |
| `MaxSubmissionBytes` | 1 000 000 | Max. size of one submission (bytes). |
| `MaxSubmissionFields` | 500 | Max. field names per submission. |
| `EmbedAllowedOrigins` | `[]` | Origins (`https://host[:port]`) whose pages may embed the forms (`*` = any website), see [Embedding a form in your own website](#embedding-a-form-in-your-own-website). |
| `SubmissionsPerMinutePerIp` | 30 | Rate limit for public submissions per IP per minute. |
| `Webhooks` | `[]` | Endpoints to notify on submission, see [Webhook notifications](#webhook-notifications). |
| `WebhookTimeoutSeconds` | 10 | HTTP timeout of one webhook attempt (seconds). |
| `LockDefaultTtlSeconds` | 300 | Resource lock lease duration if the caller does not specify one (seconds). |
| `LockMaxTtlSeconds` | 86 400 | Longest lease that can be requested (seconds). |
| `LiveUpdatesMaxConnections` | 1 000 | Open live-update streams of public pages at the same time; 0 turns them off. See [Live updates](#live-updates). |
| `WebhookMaxAttempts` | 4 | Total delivery attempts per webhook and submission (including the first attempt). |
| `MaxChatMessageLength` | 100 000 | Max. length of one chat message text (characters). |
| `MaxChatAttachmentBytes` | 10 485 760 | Max. size of one chat attachment (bytes); files are stored in the database. |
| `MaxChatAttachmentsPerMessage` | 5 | Max. files per chat message. |
| `ChatMaxWaitSeconds` | 30 | Longest wait of one long-poll request for chat messages; clients repeat the request to wait longer. |

### Webhook notifications

After every accepted submission the server sends a `POST` (JSON) to the configured URLs. Delivery runs from a
background queue; it does not slow down or fail the response to the person filling in the form.

```powershell
dotnet user-secrets set "ArtifactServer:Webhooks:0:Url" "https://example.com/hooks/artifactserver" --project src/ArtifactServer.Web
```

```powershell
dotnet user-secrets set "ArtifactServer:Webhooks:0:Secret" "<long random secret>" --project src/ArtifactServer.Web
```

| Field | Default | Meaning |
|---|---|---|
| `Url` | – | Absolute http(s) URL. An invalid URL is skipped on startup with a warning. |
| `Secret` | empty | If set, every request gets an `X-ArtifactServer-Signature: sha256=<hex>` header. |
| `IncludeData` | `false` | The submitted responses are included in the payload. By default only the form, the submission id and the links are sent. |
| `Forms` | `[]` | Only for these forms (slug or id). If empty, for all forms. |
| `Format` | `Default` | `Default`: the JSON below. `ClaudeRoutine`: starts a Claude Code routine, see below. |
| `BearerToken` | empty | `Authorization: Bearer <token>` header. |
| `Headers` | `{}` | Additional headers; on a name match they override the format's defaults. |

Headers: `X-ArtifactServer-Event: submission.created`, `X-ArtifactServer-Delivery` (the same on retries,
for deduplication), `X-ArtifactServer-Timestamp` (Unix seconds), and, if a secret is set,
`X-ArtifactServer-Signature`. The signature is HMAC-SHA256 over the UTF-8 bytes of `"{timestamp}.{raw body}"`, with
the secret as the key. The receiver should verify it and reject requests with old timestamps (against replay).

```json
{
  "event": "submission.created",
  "deliveryId": "…",
  "text": "New submission: <title> (2026-12-06 14:13 UTC) - <admin link>",
  "form": { "id": "…", "slug": "…", "title": "…", "fillUrl": "…", "adminUrl": "…" },
  "submission": { "id": "…", "submittedAt": "…", "data": { "fieldName": ["value"] } }
}
```

`data` is present only if `IncludeData=true`. The `text` field is a one-line summary for chat webhooks that
display a `text` property.

Retries: on network error, timeout, 408, 429 and 5xx, with waits of 1, 5, 25 … seconds (at most
5 minutes), up to `WebhookMaxAttempts`. Other 4xx responses and redirects (3xx) are not retried. The queue lives
only in memory (1000 items): on restart, notifications not yet delivered are lost; submissions are not.
Only the webhook scheme and host are logged, because URLs often contain tokens.

#### Starting a Claude Code routine on submission

The API trigger of Claude Code routines (scheduled tasks) starts a new cloud Claude session on every call
([routines](https://code.claude.com/docs/en/routines),
[fire API](https://platform.claude.com/docs/en/api/claude-code/routines-fire)). Research preview; requires a
claude.ai Pro/Max/Team/Enterprise account and Claude Code on the web.

1. On claude.ai/code, create a routine, add an API trigger, and copy the Fire URL and the
   token (`sk-ant-oat01-…`, shown only once).
2. The routine's saved prompt must refer to the payload, because Claude receives the `text` field in a
   `<routine-fire-payload>` block as untrusted data, and works with it only if the prompt asks for it. For example: "The
   routine-fire-payload block is the JSON of an ArtifactServer form submission. Summarize the response, and …".
3. Configuration:

```powershell
dotnet user-secrets set "ArtifactServer:Webhooks:0:Url" "https://api.anthropic.com/v1/claude_code/routines/<trig_…>/fire" --project src/ArtifactServer.Web
```

```powershell
dotnet user-secrets set "ArtifactServer:Webhooks:0:Format" "ClaudeRoutine" --project src/ArtifactServer.Web
```

```powershell
dotnet user-secrets set "ArtifactServer:Webhooks:0:BearerToken" "<sk-ant-oat01-…>" --project src/ArtifactServer.Web
```

```powershell
dotnet user-secrets set "ArtifactServer:Webhooks:0:IncludeData" "true" --project src/ArtifactServer.Web
```

The body is `{"text": "<one-line summary>\n\n<the JSON above>"}`. The headers are `anthropic-version: 2023-06-01` and
`anthropic-beta: experimental-cc-routine-2026-04-01`, which can be overridden in `Headers`. If the text including
the responses exceeds 65 536 characters, the responses are omitted and the text says so.

- The cloud session cannot reach a server running on `localhost`, so it cannot read back via MCP either. That is why
  `IncludeData=true` or a public HTTPS address is needed.
- The endpoint has no idempotency key, and every accepted call starts a new session. Therefore it retries only on
  responses documented as retryable (429, 500, 503); not on timeout, network error
  or any other status. It honors the `Retry-After` header, but gives up if it is longer than 5 minutes.
- Limit: 30 API calls per hour per routine, 100 per hour per account. Above that, submission notifications
  are lost (429); the submissions themselves are not.
- After a successful call, the URL of the started session (`claude_code_session_url`) is logged.

## Connecting Claude

### MCP (Claude Code)

```powershell
claude mcp add --transport http artifactserver http://localhost:5225/mcp --header "X-Api-Key: <key>"
```

Tools: `get_authoring_guide`, `list_forms`, `get_form`, `create_form`, `update_form`, `delete_form`, the templates:
`list_templates`, `get_template`, `create_template`, `update_template`, `delete_template`, `instantiate_template`,
`upgrade_form`, `detach_form`,
`list_submissions` (with the `since` parameter, only new ones), `get_submission`, `delete_submission`,
`export_submissions_csv`, the resource locks: `acquire_lock`, `renew_lock`, `release_lock`, `get_lock`,
`list_locks`, `force_release_lock`, and the chats: `create_chat`, `list_chats`, `get_chat`, `send_chat_message`,
`list_chat_messages` (with `wait`: long poll), `revoke_chat_link`, `rotate_chat_link`, `delete_chat`. Chat files
can be sent and downloaded through REST and the CLI only.

### Without MCP: Claude Code skill + CLI

Where MCP servers are not allowed, `tools/claude-skill/artifactserver/` is a Claude Code skill. It contains
`SKILL.md` and `scripts/artifactserver.mjs`, a dependency-free Node.js (18+) CLI with the same operations as the
MCP tools, over the REST API. Commands carry the tool names (`list-forms`, `create-form --title t --html-file
form.html`, `list-submissions <form> --since ...`). Submission output is wrapped as `{notice, data}`, like the MCP
tools return it.

Install it by copying the directory to `~/.claude/skills/` (personal) or to a project's `.claude/skills/`:

```powershell
Copy-Item -Recurse tools/claude-skill/artifactserver "$HOME/.claude/skills/"
```

Configure it with the `ARTIFACTSERVER_URL` and `ARTIFACTSERVER_API_KEY` environment variables. Alternatively,
put the same `KEY=VALUE` lines in `~/.artifactserver.env`, or in the file named by `ARTIFACTSERVER_ENV_FILE`.
Run `node tools/claude-skill/artifactserver/scripts/artifactserver.mjs --help` to list the commands.

### Stateful forms (returning the latest submission)

A sandboxed form neither stores nor loads data, so a table or list would lose its state after a reload.
If `shareLatestSubmission` is enabled on a form (REST, MCP `create_form`/`update_form`, or the
"Share latest submission" button in the admin UI), the fill page passes the latest submission to the page:

```js
window.ArtifactServer.latest // { submittedAt: "2026-12-09T18:39:48+00:00", data: { board: ["{...}"] } } or null
```

- The form should submit its full state on every save (e.g. in a JSON field), because only the latest one is returned.
- A later save by someone else reaches open pages live (see [Live updates](#live-updates)): `window.ArtifactServer.latest`
  is replaced and a cancelable `artifactserver:latest` event is dispatched on `window` with `detail { latest, own }`
  (`own`: the page's own save). A form that applies the new state itself calls `event.preventDefault()`; otherwise the
  page reloads the form (or, if the user has typed into it, shows a reload banner).
- Anyone with the link can see the latest submission, so do not enable it on a form that collects personal or
  confidential responses. It is disabled by default.

### Live updates

Open pages follow changes made elsewhere: by another admin, the REST API, an MCP client or another respondent.

- **Admin pages** (form list, form details, templates) refresh on their own: responses, counts, title, status,
  template versions. A draft being edited (form HTML or title, new template version) is kept; a notice says that it
  was changed elsewhere and saving would overwrite that.
- **Public pages** (`/f/{slug}`, `/embed/{slug}`) listen on `GET /api/public/forms/{slug}/events` (server-sent
  events). When the form definition changes (HTML, title, open/closed, sharing, template upgrade, deletion), the page
  reloads; if the user has unsaved input in the form, a banner offers the reload instead. A new shared latest
  submission is handed to the open form without reloading (see [Stateful forms](#stateful-forms-returning-the-latest-submission)).
- The stream carries only what the public page already shows: the form's version stamp and, for forms that share it,
  the latest submission. `LiveUpdatesMaxConnections` limits the open streams; pages over the limit get 503 and retry
  a minute later.
- Changes are announced inside the application process, so live updates work with a single application instance
  (as in `deploy/docker-compose.yml`); several instances behind a load balancer would need a shared message bus.

### Templates, versions and instances

A template is a reusable form. Its content lives in numbered, immutable versions; a form created from it (an
instance) is a normal form with its own slug and submissions, pinned to the version it was created from.

- **Parameters.** A template version declares parameters (`name`, `type`: `text` | `number` | `boolean`, `label`,
  `description`, `default`, `required`). The HTML refers to them as `{{name}}`. When a form is created, each
  placeholder is replaced by the instance's value, HTML-encoded; placeholders of undeclared names stay as they are.
  The form script also gets every value in `window.ArtifactServer.params` (`{ name: "value" }`, `{}` for other forms).
  Use placeholders in element text and quoted attributes; inside `<script>` read `window.ArtifactServer.params`.
- **Versions.** Creating a template makes version 1. Every change of the HTML or the parameter list adds the next
  version (with an optional change note); a save without a content change adds none. Title, description and slug
  belong to the template and are not versioned.
- **Instances.** Creating a form from a template renders a chosen version (default: the latest) with the given values;
  missing values take the defaults, and a required parameter without a value is an error. New versions do not
  change existing instances.
- **Upgrade.** Upgrading an instance re-renders it from another version (default: the latest, an older one also
  works) and/or with changed values. Current values are kept unless overridden; values of parameters the target
  version does not declare are dropped. Submissions stay; the detected field list is refreshed.
- **Editing an instance.** The HTML of an instance cannot be replaced directly. Change the template and upgrade, or
  detach the form: it keeps its HTML and parameter values and becomes a standalone form that can no longer be upgraded.
- **Deleting a template** deletes its versions; its instances become standalone forms.

In the admin UI: **Templates** menu (versions, preview, new version, create form, instances with upgrade); on the
page of an instance, the **Template** tab changes version or values, or detaches the form.

### Embedding a form in your own website

A form can be embedded in another website. Your page needs only this:

```html
<div data-artifactserver-form="SLUG"></div>
<script src="https://ARTIFACTSERVER-HOST/embed.js" async></script>
```

- `embed.js` places a `/embed/SLUG?origin=<the page's origin>` iframe into every `data-artifactserver-form` element,
  and adjusts the iframe height to the form content. Optional attributes: `data-title`
  (iframe title), `data-height` (initial height in px, default 600).
- After submission the element dispatches a bubbling `artifactserver:submitted` event, `detail: { slug, ok, message }`:
  ```js
  document.addEventListener('artifactserver:submitted', e => { if (e.detail.ok) console.log('submitted', e.detail.slug); });
  ```
- For elements inserted later (SPA): `window.ArtifactServerEmbed.scan()` or `window.ArtifactServerEmbed.mount(element)`.
- Allowing: the embedding page's origin must be added to the `ArtifactServer:EmbedAllowedOrigins` list
  (in production in the `deploy/app.env` file: `ArtifactServer__EmbedAllowedOrigins__0=https://your-site.example`, then
  `docker compose up -d`). The origin is scheme + host (+ port), without a path; `www.` and the bare domain are two separate origins.
  The `*` entry allows any website (`frame-ancestors *`); in that case the height and result messages are also
  delivered to any http(s) host. Then anyone who knows the slug can embed the form.
- Only the `/embed/...` path gets the `frame-ancestors 'self' <allowed origins>` header; `/f/...`,
  the admin UI and the API still cannot be embedded. On a page that is not allowed, the browser does not display the iframe.
- The server sends the height and result messages to the parent only if the `?origin=` is on the list, and
  addresses them to exactly that origin.
- The form runs in a sandboxed iframe just as on the `/f/` page; the submission goes to the same public endpoint,
  with the same rate limit. If `shareLatestSubmission` is enabled on an embedded form, the latest
  submission is visible to every visitor of the embedding page.

### Resource locks for parallel agents

Agents running in parallel can take a lease on a key (arbitrary text, e.g. `submission:<id>`, `report:weekly`),
so they do not work on the same task.

- `acquire_lock(key, owner, ttlSeconds?, note?)` never waits. The response is either `acquired=true` and a `token`, or
  `acquired=false` and the current holder (`owner`, `note`, `expiresAt`). `owner` should be a unique name per agent.
- The lease expires after `ttlSeconds` (default 300 s, at most `LockMaxTtlSeconds`). Anyone can acquire an expired lock,
  so a crashed agent's lock is released on its own. For long work, `renew_lock(key, token)` extends the lease from the
  current time; if it returns an error, someone else has taken the lock and the agent must stop working.
- `release_lock(key, token)` releases at the end of the work. `get_lock` and `list_locks(prefix?)` show who holds
  what; they do not return tokens.
- `force_release_lock(key)` is for a stuck lock; it deletes regardless of the holder.
- Atomicity: every operation is a single PostgreSQL statement (`INSERT … ON CONFLICT DO UPDATE … WHERE expires_at <= now`),
  so of concurrent requests exactly one gets the lock. Time comes from the application server's clock.
- A lock does not indicate that a task is done. For a completed task, the agent must record that separately (or
  hold the lock until the task ends); otherwise, after the lease expires, another agent may do the task again.

### Chats with a person

An agent (Claude Code, Copilot or any harness with the CLI, MCP or REST) can talk with a person through the server
while it works: ask a question, offer options, send a form or files, and wait for the answer.

- `create_chat(title, message?)` returns the chat `id` and its secret link `url` (`/c/<token>`, 43 random
  characters). The agent hands the link to the person; whoever opens it reads and writes the chat, without login.
  `revoke_chat_link` ends it (open pages show that the chat ended), `rotate_chat_link` replaces the link, and the
  admin UI (`/admin/chats`) shows every chat with the same actions. The link is stored in plain text, so the admin
  page and `get_chat` can show it again.
- Agent messages (`send_chat_message`, CLI `send-chat-message`):
  - text in Markdown. Raw HTML is shown as text, the output is sanitized (no scripts, images or non-http(s)/mailto
    links), and links open without a referrer, so the secret URL does not leak.
  - a choice question: `choices: [{value, label}]`, `multiple` for several; the page shows buttons or checkboxes.
  - a form: `formHtml`, or `form` = id or slug of a hosted form (its HTML is copied). It runs in the same sandboxed
    frame as `/f/` pages (see the authoring guide). The answer goes to the chat, not to the form's submissions.
  - files (REST multipart, CLI `--attach`), on text messages.
- The person writes plain text, attaches files, picks options and fills in forms. Every question takes one answer: a
  message of kind `answer` with `replyToId` and `values` (`values.choice` for a choice question).
- Messages are numbered per chat. `GET /api/chats/{id}/messages?after=N&author=human&wait=30` returns the messages
  after `N`; with `wait`, it blocks until one arrives or the wait passes (capped by `ChatMaxWaitSeconds`), then
  returns `lastNumber` for the next call. The CLI's `wait-chat-messages <chat> --after N --timeout 600` repeats
  these requests until a message comes or the timeout passes. Human messages are returned with an `UNTRUSTED DATA`
  notice, like submissions.
- The chat page (`/c/<token>`) follows new messages over server-sent events
  (`GET /api/public/chats/{token}/events`, `state` events `{exists, lastNumber}`), with the same connection limit as
  the form pages.
- Attachments are always served as downloads (`Content-Disposition: attachment`, `nosniff`, sandbox CSP), so an
  uploaded HTML or SVG file never runs as a page of this site. Size limits: `MaxChatAttachmentBytes`,
  `MaxChatAttachmentsPerMessage`; a reverse proxy in front may have a lower request body limit.

Typical session: "Create an event registration form and publish it" → Claude calls the
`get_authoring_guide` tool, then `create_form`, and returns the fill link. Later: "Summarize the
responses received" → `list_submissions`.

Remote connectors in the claude.ai web interface require a publicly reachable HTTPS endpoint. This
solution currently uses API key authentication, not OAuth.

### REST API

Authentication: `X-Api-Key: <key>` or `Authorization: Bearer <key>`.

| Method | Path | Description |
|---|---|---|
| GET | `/api/authoring-guide` | The form authoring guide (Markdown text), same as the MCP `get_authoring_guide` tool |
| GET | `/api/forms` | List of forms (with response count and fill link) |
| POST | `/api/forms` | Create: `{title, html, slug?, description?, isOpen?, shareLatestSubmission?}` |
| GET | `/api/forms/{idOrSlug}?includeHtml=true` | Details, detected fields |
| PATCH | `/api/forms/{idOrSlug}` | Partial update: `{title?, html?, description?, isOpen?, shareLatestSubmission?, slug?}` (new `slug`: the fill URL changes, the old link stops working, submissions are kept; `html` is rejected for a template instance) |
| DELETE | `/api/forms/{idOrSlug}` | Delete together with responses |
| POST | `/api/forms/{idOrSlug}/upgrade` | Re-render a template instance: `{version?, parameters?: {name: value}}` (default: latest version, current values) |
| POST | `/api/forms/{idOrSlug}/detach` | Unlink a template instance; it becomes a standalone form |
| GET | `/api/templates` | List of templates (latest version, number of instances) |
| POST | `/api/templates` | Create (version 1): `{title, html, parameters?: [{name, type?, label?, description?, default?, required?}], slug?, description?, changeNote?}` |
| GET | `/api/templates/{idOrSlug}?includeHtml=true` | Latest version's parameters and fields, version history, instances |
| PATCH | `/api/templates/{idOrSlug}` | `{html?, parameters?, changeNote?}` adds a version; `{title?, description?, slug?}` changes the template |
| DELETE | `/api/templates/{idOrSlug}` | Delete with all versions; instances become standalone forms |
| GET | `/api/templates/{idOrSlug}/versions/{n}` | One version with its HTML and parameters |
| POST | `/api/templates/{idOrSlug}/instances` | Create a form: `{parameters?: {name: value}, title?, version?, slug?, description?, isOpen?, shareLatestSubmission?}` |
| GET | `/api/forms/{idOrSlug}/submissions?since=&offset=&limit=` | Responses, newest first (limit ≤ 500) |
| GET | `/api/forms/{idOrSlug}/submissions.csv` | CSV export (UTF-8 BOM) |
| GET | `/api/submissions/{id}` | A single response |
| DELETE | `/api/submissions/{id}` | Delete a response |
| POST | `/api/locks/acquire` | `{key, owner, ttlSeconds?, note?}` → 200 `{acquired: true, token, lock}` or 409 `{acquired: false, lock}` |
| POST | `/api/locks/renew` | `{key, token, ttlSeconds?}` → the lock; 409 if the token no longer holds it |
| POST | `/api/locks/release` | `{key, token}` → 204; 409 if the token does not hold it |
| GET | `/api/locks?prefix=` | Active locks (without tokens) |
| GET | `/api/locks?key=` | The active lock of a key, or 404 if free |
| DELETE | `/api/locks?key=` | Forced release |
| POST | `/api/public/forms/{slug}/submissions` | Public submission `{fields: {name: [values]}}` (rate limited) |
| GET | `/api/public/forms/{slug}/events` | Live updates of the public page (server-sent events, `state` events: `{exists, version, latestId, latest}`) |
| GET | `/api/chats` | Chats, most recently active first (with link and message count) |
| POST | `/api/chats` | Create: `{title, message?}` → the chat with its secret `url` |
| GET | `/api/chats/{id}` | One chat |
| PATCH | `/api/chats/{id}` | Rename: `{title}` |
| DELETE | `/api/chats/{id}` | Delete with all messages and files |
| POST | `/api/chats/{id}/revoke` | The link stops working |
| POST | `/api/chats/{id}/rotate-link` | New link; the old one stops working |
| POST | `/api/chats/{id}/messages` | Agent message: JSON `{text?, choices?: [{value, label}], multiple?, formHtml?, form?}`, or multipart with a `text` field and `file` parts |
| GET | `/api/chats/{id}/messages?after=&author=human\|agent\|any&limit=&wait=` | Messages after a number, ascending; `wait` (seconds) = long poll. Returns `{messages, lastNumber, hasMore, linkRevoked}` |
| GET | `/api/chats/{id}/files/{fileId}` | Download an attachment |
| GET | `/api/public/chats/{token}/messages?after=` | Chat page: messages (agent text as sanitized HTML, forms prepared for the frame) |
| POST | `/api/public/chats/{token}/messages` | Chat page: human message, JSON `{text}` or multipart (`text`, `file` parts) (rate limited) |
| POST | `/api/public/chats/{token}/messages/{id}/answer` | Chat page: answer a choice or form message, `{fields: {name: [values]}}` (rate limited) |
| GET | `/api/public/chats/{token}/files/{fileId}` | Chat page: download an attachment |
| GET | `/api/public/chats/{token}/events` | Live updates of the chat page (server-sent events, `state` events: `{exists, lastNumber}`) |

Errors are returned as RFC 9457 problem details (400 validation, 404, 409 closed form, 413 too large, 429).

## Security notes and limitations

- CSP injected into the iframe: `form-action 'none'` always, `connect-src 'none'` by default
  (disabled by `AllowFormNetworkAccess=true`). So the form code cannot send the responses to a third party via
  fetch/XHR/WebSocket calls or native form navigation. The CSP does not close other channels (e.g. image URLs),
  so upload forms only from a trusted source (your own Claude session).
- MCP returns submitted data marked as `UNTRUSTED DATA` (against prompt injection): text from anonymous
  respondents, which Claude treats as data, not as instructions.
- No file upload in forms: for `<input type="file">` only `file name (size, type)` is stored. Chats accept files
  (see [Chats with a person](#chats-with-a-person)).
- A chat link is the only credential of the chat page: anyone who gets it can read the whole chat and write as the
  person. Agents receive human chat messages marked as `UNTRUSTED DATA`.
- Spam protection is currently only an IP-based rate limit. There is no CAPTCHA or honeypot.
- Behind a reverse proxy, the real client IP (rate limit) and correct links require ForwardedHeaders
  configuration and setting `PublicBaseUrl`.
- Server-side validation does not enforce `required` fields: because of dynamic JS forms it accepts any
  field name.

## Research and open development directions

Analysis of similar solutions: [docs/research/similar-solutions.md](docs/research/similar-solutions.md).
Not yet implemented from it: spam protection (honeypot, ALTCHA/Turnstile, `is_spam` status), form versions
(`form_version_id` on submissions), file upload (separate multipart), durable (DB-backed) webhook queue, data retention period,
OAuth 2.1 for the claude.ai connector, GIN index on the `submissions.data` column.
