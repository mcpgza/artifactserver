using System.Text;
using ArtifactServer.Application.Common;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Notifications;
using ArtifactServer.Domain.Forms;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Application.Submissions;

public sealed class SubmissionService(
    IFormRepository forms,
    ISubmissionRepository submissions,
    FormService formService,
    IOptions<ArtifactServerOptions> options,
    TimeProvider clock,
    ISubmissionNotifier notifier,
    IPublicUrlProvider urls,
    IChangeNotifier changes)
{
    public const int MaxPageSize = 500;
    public const int MaxFieldNameLength = 200;
    private readonly ArtifactServerOptions _options = options.Value;

    public async Task<SubmitResult> SubmitAsync(string slug, SubmitRequest request, CancellationToken ct = default)
    {
        var form = await forms.GetBySlugAsync(slug, ct) ?? throw new NotFoundException($"Form '{slug}' was not found.");
        if (!form.IsOpen) throw new FormClosedException(slug);

        var fields = request.Fields ?? [];
        if (fields.Count == 0) throw ValidationException.For("fields", "The submission contains no fields.");
        if (fields.Count > _options.MaxSubmissionFields)
            throw ValidationException.For("fields", $"The submission contains more than {_options.MaxSubmissionFields} fields.");

        var clean = new Dictionary<string, string[]>(fields.Count);
        foreach (var (name, values) in fields)
        {
            var key = name?.Trim();
            if (string.IsNullOrEmpty(key) || key.Length > MaxFieldNameLength)
                throw ValidationException.For("fields", $"Field names must be 1-{MaxFieldNameLength} characters.");
            clean[key] = (values ?? []).Select(v => v ?? string.Empty).ToArray();
        }

        var submission = Submission.Create(form.Id, clean, clock.GetUtcNow());
        submissions.Add(submission);
        await submissions.SaveChangesAsync(ct);

        // Queued, not sent inline: a slow or failing receiver must not delay or fail the respondent's submit.
        notifier.Notify(new SubmissionReceived(form.Id, form.Slug, form.Title, submission.Id, submission.SubmittedAt,
            submission.Data, urls.FillUrl(form.Slug), urls.AdminFormUrl(form.Id)));
        changes.Publish(new ChangeEvent(ChangeKind.SubmissionsChanged, form.Id));
        return new SubmitResult(submission.Id, submission.SubmittedAt);
    }

    public async Task<PagedResult<SubmissionDto>> ListAsync(string formIdOrSlug, DateTimeOffset? since = null,
        int offset = 0, int limit = 100, CancellationToken ct = default)
    {
        var form = await formService.FindAsync(formIdOrSlug, ct);
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, MaxPageSize);
        var (items, total) = await submissions.ListAsync(form.Id, since, offset, limit, ct);
        return new PagedResult<SubmissionDto>(items.Select(ToDto).ToList(), total, offset, limit);
    }

    public async Task<SubmissionDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        var s = await submissions.GetByIdAsync(id, ct) ?? throw new NotFoundException($"Submission '{id}' was not found.");
        return ToDto(s);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var s = await submissions.GetByIdAsync(id, ct) ?? throw new NotFoundException($"Submission '{id}' was not found.");
        submissions.Remove(s);
        await submissions.SaveChangesAsync(ct);
        changes.Publish(new ChangeEvent(ChangeKind.SubmissionsChanged, s.FormId));
    }

    /// <summary>Column order for tabular views: detected fields in document order, then extra keys seen in submissions.</summary>
    public async Task<IReadOnlyList<string>> ColumnsAsync(string formIdOrSlug, IEnumerable<SubmissionDto> items, CancellationToken ct = default)
    {
        var form = await formService.FindAsync(formIdOrSlug, ct);
        return OrderedColumns(form.Fields.Select(f => f.Name), items.Select(i => i.Data.Keys));
    }

    /// <summary>
    /// CSV (RFC 4180 quoting). Multiple values of one field are joined with "; ".
    /// </summary>
    public async Task<string> ExportCsvAsync(string formIdOrSlug, CancellationToken ct = default)
    {
        var form = await formService.FindAsync(formIdOrSlug, ct);
        var all = new List<Submission>();
        for (var offset = 0; ; offset += MaxPageSize)
        {
            var (items, total) = await submissions.ListAsync(form.Id, null, offset, MaxPageSize, ct);
            all.AddRange(items);
            if (offset + MaxPageSize >= total) break;
        }

        var columns = OrderedColumns(form.Fields.Select(f => f.Name), all.Select(s => s.Data.Keys));
        var sb = new StringBuilder();
        sb.AppendJoin(',', new[] { "submission_id", "submitted_at" }.Concat(columns).Select(Csv)).Append("\r\n");
        foreach (var s in all.OrderBy(s => s.SubmittedAt))
        {
            var cells = new List<string> { s.Id.ToString(), s.SubmittedAt.ToString("O") };
            cells.AddRange(columns.Select(c => s.Data.TryGetValue(c, out var v) ? string.Join("; ", v) : string.Empty));
            sb.AppendJoin(',', cells.Select(Csv)).Append("\r\n");
        }
        return sb.ToString();
    }

    public static IReadOnlyList<string> OrderedColumns(IEnumerable<string> detected, IEnumerable<IEnumerable<string>> submittedKeys)
    {
        var columns = detected.ToList();
        var known = new HashSet<string>(columns);
        foreach (var key in submittedKeys.SelectMany(k => k))
            if (known.Add(key)) columns.Add(key);
        return columns;
    }

    public static string Csv(string value)
    {
        // A leading =, +, -, @ is evaluated as a formula by spreadsheet apps (CSV injection).
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@') value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    private static SubmissionDto ToDto(Submission s) => new(s.Id, s.FormId, s.SubmittedAt, s.Data);
}
