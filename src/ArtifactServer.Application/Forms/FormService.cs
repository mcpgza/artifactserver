using ArtifactServer.Application.Common;
using ArtifactServer.Application.Notifications;
using ArtifactServer.Domain.Forms;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Application.Forms;

public sealed class FormService(
    IFormRepository forms,
    IFormHtmlAnalyzer analyzer,
    IPublicUrlProvider urls,
    IOptions<ArtifactServerOptions> options,
    TimeProvider clock,
    IChangeNotifier changes)
{
    private readonly ArtifactServerOptions _options = options.Value;

    public async Task<IReadOnlyList<FormSummaryDto>> ListAsync(CancellationToken ct = default)
    {
        var rows = await forms.ListWithCountsAsync(ct);
        return rows.Select(r => ToSummary(r.Form, r.SubmissionCount)).ToList();
    }

    /// <summary>Accepts either the form id (GUID) or its slug.</summary>
    public async Task<FormDetailsDto> GetAsync(string idOrSlug, bool includeHtml, CancellationToken ct = default)
    {
        var form = await FindAsync(idOrSlug, ct);
        var count = await forms.CountSubmissionsAsync(form.Id, ct);
        return ToDetails(form, count, includeHtml);
    }

    public async Task<PublicFormDto?> GetPublicAsync(string slug, CancellationToken ct = default)
    {
        var form = await forms.GetBySlugAsync(slug, ct);
        if (form is null) return null;
        var (latestId, latest) = await SharedLatestAsync(form, ct);
        return new PublicFormDto(form.Slug, form.Title, form.Description, form.IsOpen, form.Html, latest, form.Parameters,
            LiveVersion(form), latestId);
    }

    /// <summary>Current live state of a public form (see <see cref="LiveFormStateDto"/>); only data the public page already shows.</summary>
    public async Task<LiveFormStateDto> GetLiveStateAsync(Guid formId, CancellationToken ct = default)
    {
        var form = await forms.GetByIdAsync(formId, ct);
        if (form is null) return LiveFormStateDto.Deleted;
        var (latestId, latest) = await SharedLatestAsync(form, ct);
        return new LiveFormStateDto(true, LiveVersion(form), latestId, latest);
    }

    /// <summary>Id of the form with this slug, for the public live-update stream; null if there is none.</summary>
    public async Task<Guid?> FindPublicIdAsync(string slug, CancellationToken ct = default) =>
        (await forms.GetBySlugAsync(slug, ct))?.Id;

    // Every change of the definition sets UpdatedAt (Form mutators), so it identifies the rendered version.
    private static string LiveVersion(Form form) => form.UpdatedAt.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task<(Guid? Id, LatestSubmissionDto? Latest)> SharedLatestAsync(Form form, CancellationToken ct)
    {
        if (!form.ShareLatestSubmission || !form.IsOpen) return (null, null);
        var s = await forms.GetLatestSubmissionAsync(form.Id, ct);
        return s is null ? (null, null) : (s.Id, new LatestSubmissionDto(s.SubmittedAt, s.Data));
    }

    public async Task<FormDetailsDto> CreateAsync(CreateFormRequest request, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var title = ValidateTitle(request.Title, errors);
        var description = ValidateDescription(request.Description, errors);
        var analysis = ValidateHtml(request.Html, errors);
        var slug = await ResolveSlugAsync(request.Slug, title, errors, ct);
        if (errors.Count > 0) throw new ValidationException(errors);

        var form = Form.Create(slug!, title!, description, request.Html, analysis!.Fields, request.IsOpen, clock.GetUtcNow(),
            request.ShareLatestSubmission);
        forms.Add(form);
        await forms.SaveChangesAsync(ct);
        changes.Publish(new ChangeEvent(ChangeKind.FormUpdated, form.Id));
        return ToDetails(form, 0, includeHtml: false);
    }

    public async Task<FormDetailsDto> UpdateAsync(string idOrSlug, UpdateFormRequest request, CancellationToken ct = default)
    {
        var form = await FindAsync(idOrSlug, ct);
        var errors = new Dictionary<string, string[]>();
        var now = clock.GetUtcNow();

        var title = request.Title is null ? null : ValidateTitle(request.Title, errors);
        var description = request.Description is null ? null : ValidateDescription(request.Description, errors);
        if (request.Html is not null && form.TemplateId is not null)
            errors["html"] = [$"This form is an instance of a template (version {form.TemplateVersion}): change the template and " +
                              "upgrade the form, or detach it from the template before editing its HTML."];
        var analysis = request.Html is null || form.TemplateId is not null ? null : ValidateHtml(request.Html, errors);
        var slug = request.Slug?.Trim();
        if (slug is not null && slug != form.Slug) slug = await ResolveSlugAsync(slug, null, errors, ct);
        if (errors.Count > 0) throw new ValidationException(errors);

        if (slug is not null && slug != form.Slug) form.ChangeSlug(slug, now);
        if (title is not null) form.Rename(title, now);
        if (request.Description is not null) form.Describe(description, now);
        if (analysis is not null) form.ReplaceHtml(request.Html!, analysis.Fields, now);
        if (request.IsOpen is { } open) form.SetOpen(open, now);
        if (request.ShareLatestSubmission is { } share) form.SetShareLatestSubmission(share, now);

        await forms.SaveChangesAsync(ct);
        changes.Publish(new ChangeEvent(ChangeKind.FormUpdated, form.Id));
        return ToDetails(form, await forms.CountSubmissionsAsync(form.Id, ct), includeHtml: false);
    }

    public async Task DeleteAsync(string idOrSlug, CancellationToken ct = default)
    {
        var form = await FindAsync(idOrSlug, ct);
        forms.Remove(form);
        await forms.SaveChangesAsync(ct);
        changes.Publish(new ChangeEvent(ChangeKind.FormDeleted, form.Id));
        if (form.TemplateId is { } templateId) changes.Publish(new ChangeEvent(ChangeKind.TemplateUpdated, templateId));
    }

    /// <summary>Analyzes HTML without saving (upload preview).</summary>
    public FormHtmlAnalysis Analyze(string html) => analyzer.Analyze(html);

    internal async Task<Form> FindAsync(string idOrSlug, CancellationToken ct)
    {
        var form = Guid.TryParse(idOrSlug, out var id)
            ? await forms.GetByIdAsync(id, ct)
            : await forms.GetBySlugAsync(idOrSlug.Trim(), ct);
        return form ?? throw new NotFoundException($"Form '{idOrSlug}' was not found.");
    }

    internal static string? ValidateTitle(string? title, Dictionary<string, string[]> errors)
    {
        var t = title?.Trim();
        if (string.IsNullOrEmpty(t)) { errors["title"] = ["Title is required."]; return null; }
        if (t.Length > Form.MaxTitleLength) { errors["title"] = [$"Title is longer than {Form.MaxTitleLength} characters."]; return null; }
        return t;
    }

    internal static string? ValidateDescription(string? description, Dictionary<string, string[]> errors)
    {
        var d = description?.Trim();
        if (string.IsNullOrEmpty(d)) return null;
        if (d.Length > Form.MaxDescriptionLength) errors["description"] = [$"Description is longer than {Form.MaxDescriptionLength} characters."];
        return d;
    }

    internal FormHtmlAnalysis? ValidateHtml(string? html, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(html)) { errors["html"] = ["HTML is required."]; return null; }
        if (html.Length > _options.MaxFormHtmlLength) { errors["html"] = [$"HTML is longer than {_options.MaxFormHtmlLength} characters."]; return null; }
        var analysis = analyzer.Analyze(html);
        if (analysis.FormCount == 0) { errors["html"] = ["The HTML contains no <form> element."]; return null; }
        return analysis;
    }

    /// <summary>A free form slug: the requested one (validated) or one generated from the title.</summary>
    internal async Task<string?> ResolveSlugAsync(string? requested, string? title, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            string slug;
            do slug = SlugGenerator.FromTitle(title ?? "form");
            while (await forms.SlugExistsAsync(slug, ct));
            return slug;
        }
        var s = requested.Trim();
        if (!SlugGenerator.IsValid(s))
            errors["slug"] = [$"Slug may contain only a-z, 0-9 and single dashes, max {Form.MaxSlugLength} characters."];
        else if (await forms.SlugExistsAsync(s, ct))
            errors["slug"] = ["Slug is already in use."];
        return s;
    }

    private FormSummaryDto ToSummary(Form f, int count) =>
        new(f.Id, f.Slug, f.Title, f.Description, f.IsOpen, f.CreatedAt, f.UpdatedAt, count, urls.FillUrl(f.Slug),
            f.TemplateId, f.TemplateVersion);

    private FormDetailsDto ToDetails(Form f, int count, bool includeHtml) =>
        new(f.Id, f.Slug, f.Title, f.Description, f.IsOpen, f.CreatedAt, f.UpdatedAt, count, urls.FillUrl(f.Slug),
            f.Fields, includeHtml ? f.Html : null, f.ShareLatestSubmission, f.TemplateId, f.TemplateVersion, f.Parameters);
}
