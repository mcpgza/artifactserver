using ArtifactServer.Application.Common;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Notifications;
using ArtifactServer.Domain.Forms;
using ArtifactServer.Domain.Templates;

namespace ArtifactServer.Application.Templates;

public sealed class TemplateService(
    ITemplateRepository templates,
    IFormRepository forms,
    FormService formService,
    IPublicUrlProvider urls,
    TimeProvider clock,
    IChangeNotifier changes)
{
    public async Task<IReadOnlyList<TemplateSummaryDto>> ListAsync(CancellationToken ct = default)
    {
        var rows = await templates.ListWithCountsAsync(ct);
        return rows.Select(r => new TemplateSummaryDto(r.Template.Id, r.Template.Slug, r.Template.Title, r.Template.Description,
            r.Template.LatestVersion, r.Template.CreatedAt, r.Template.UpdatedAt, r.InstanceCount)).ToList();
    }

    /// <summary>Accepts either the template id (GUID) or its slug.</summary>
    public async Task<TemplateDetailsDto> GetAsync(string idOrSlug, bool includeHtml, CancellationToken ct = default)
    {
        var template = await FindAsync(idOrSlug, ct);
        return await ToDetailsAsync(template, includeHtml, ct);
    }

    public async Task<TemplateVersionDto> GetVersionAsync(string idOrSlug, int number, CancellationToken ct = default)
    {
        var template = await FindAsync(idOrSlug, ct);
        var version = await FindVersionAsync(template, number, ct);
        return ToVersionDto(version);
    }

    public async Task<TemplateDetailsDto> CreateAsync(CreateTemplateRequest request, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var title = FormService.ValidateTitle(request.Title, errors);
        var description = FormService.ValidateDescription(request.Description, errors);
        var changeNote = ValidateChangeNote(request.ChangeNote, errors);
        var parameters = TemplateRenderer.NormalizeDeclarations(request.Parameters, errors);
        var analysis = ValidateTemplateHtml(request.Html, parameters, errors);
        var slug = await ResolveSlugAsync(request.Slug, title, errors, ct);
        if (errors.Count > 0) throw new ValidationException(errors);

        var (template, version) = FormTemplate.Create(slug!, title!, description, request.Html, parameters, analysis!.Fields,
            changeNote, clock.GetUtcNow());
        templates.Add(template);
        templates.AddVersion(version);
        await templates.SaveChangesAsync(ct);
        changes.Publish(new ChangeEvent(ChangeKind.TemplateUpdated, template.Id));
        return await ToDetailsAsync(template, includeHtml: false, ct);
    }

    public async Task<TemplateDetailsDto> UpdateAsync(string idOrSlug, UpdateTemplateRequest request, CancellationToken ct = default)
    {
        var template = await FindAsync(idOrSlug, ct);
        var errors = new Dictionary<string, string[]>();
        var now = clock.GetUtcNow();

        var title = request.Title is null ? null : FormService.ValidateTitle(request.Title, errors);
        var description = request.Description is null ? null : FormService.ValidateDescription(request.Description, errors);
        var changeNote = ValidateChangeNote(request.ChangeNote, errors);
        var slug = request.Slug?.Trim();
        if (slug is not null && slug != template.Slug) slug = await ResolveSlugAsync(slug, null, errors, ct);

        FormTemplateVersion? newVersion = null;
        if (request.Html is not null || request.Parameters is not null)
        {
            var latest = await FindVersionAsync(template, template.LatestVersion, ct);
            var html = request.Html ?? latest.Html;
            var parameters = request.Parameters is null
                ? latest.Parameters
                : TemplateRenderer.NormalizeDeclarations(request.Parameters, errors);
            var analysis = ValidateTemplateHtml(html, parameters, errors);
            if (errors.Count == 0 && !SameContent(latest, html, parameters))
                newVersion = template.AddVersion(html, parameters, analysis!.Fields, changeNote, now);
        }
        if (errors.Count > 0) throw new ValidationException(errors);

        if (slug is not null && slug != template.Slug) template.ChangeSlug(slug, now);
        if (title is not null) template.Rename(title, now);
        if (request.Description is not null) template.Describe(description, now);
        if (newVersion is not null) templates.AddVersion(newVersion);

        await templates.SaveChangesAsync(ct);
        changes.Publish(new ChangeEvent(ChangeKind.TemplateUpdated, template.Id));
        return await ToDetailsAsync(template, includeHtml: false, ct);
    }

    /// <summary>Deletes the template and its versions. Its instances become standalone forms; their HTML and submissions stay.</summary>
    public async Task DeleteAsync(string idOrSlug, CancellationToken ct = default)
    {
        var template = await FindAsync(idOrSlug, ct);
        var now = clock.GetUtcNow();
        var instances = await templates.ListInstancesAsync(template.Id, ct);
        foreach (var form in instances) form.DetachFromTemplate(now);
        templates.Remove(template);
        await templates.SaveChangesAsync(ct);
        changes.Publish(new ChangeEvent(ChangeKind.TemplateDeleted, template.Id));
        foreach (var form in instances) changes.Publish(new ChangeEvent(ChangeKind.FormUpdated, form.Id));
    }

    public async Task<FormDetailsDto> InstantiateAsync(string idOrSlug, InstantiateTemplateRequest request, CancellationToken ct = default)
    {
        var template = await FindAsync(idOrSlug, ct);
        var version = await FindVersionAsync(template, request.Version ?? template.LatestVersion, ct);
        var errors = new Dictionary<string, string[]>();
        var title = FormService.ValidateTitle(string.IsNullOrWhiteSpace(request.Title) ? template.Title : request.Title, errors);
        var description = FormService.ValidateDescription(request.Description, errors);
        var values = TemplateRenderer.ResolveValues(version.Parameters, request.Parameters, errors);
        var slug = await formService.ResolveSlugAsync(request.Slug, title, errors, ct);
        if (errors.Count > 0) throw new ValidationException(errors);

        var (html, fields) = Render(version, values);
        var now = clock.GetUtcNow();
        var form = Form.Create(slug!, title!, description, html, fields, request.IsOpen, now, request.ShareLatestSubmission);
        form.ApplyTemplate(template.Id, version.Number, values, html, fields, now);
        forms.Add(form);
        await forms.SaveChangesAsync(ct);
        PublishInstanceChange(form.Id, template.Id);
        return await formService.GetAsync(form.Id.ToString(), includeHtml: false, ct);
    }

    /// <summary>Re-renders a template instance from another version and/or with changed parameter values; submissions stay.</summary>
    public async Task<FormDetailsDto> UpgradeFormAsync(string formIdOrSlug, UpgradeFormRequest request, CancellationToken ct = default)
    {
        var form = await formService.FindAsync(formIdOrSlug, ct);
        if (form.TemplateId is not { } templateId)
            throw ValidationException.For("form", $"Form '{form.Slug}' was not created from a template.");
        var template = await templates.GetByIdAsync(templateId, ct)
                       ?? throw new NotFoundException($"Template '{templateId}' was not found.");
        var version = await FindVersionAsync(template, request.Version ?? template.LatestVersion, ct);

        // Current values, overridden by the given ones; only names the target version declares are kept.
        var declared = version.Parameters.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var merged = form.Parameters.Where(kv => declared.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => (string?)kv.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in request.Parameters ?? new Dictionary<string, string?>()) merged[key.Trim()] = value;

        var errors = new Dictionary<string, string[]>();
        var values = TemplateRenderer.ResolveValues(version.Parameters, merged, errors);
        if (errors.Count > 0) throw new ValidationException(errors);

        var (html, fields) = Render(version, values);
        form.ApplyTemplate(template.Id, version.Number, values, html, fields, clock.GetUtcNow());
        await forms.SaveChangesAsync(ct);
        PublishInstanceChange(form.Id, template.Id);
        return await formService.GetAsync(form.Id.ToString(), includeHtml: false, ct);
    }

    /// <summary>Unlinks an instance from its template, so its HTML can be edited directly. Cannot be undone.</summary>
    public async Task<FormDetailsDto> DetachFormAsync(string formIdOrSlug, CancellationToken ct = default)
    {
        var form = await formService.FindAsync(formIdOrSlug, ct);
        if (form.TemplateId is null)
            throw ValidationException.For("form", $"Form '{form.Slug}' is not linked to a template.");
        var templateId = form.TemplateId.Value;
        form.DetachFromTemplate(clock.GetUtcNow());
        await forms.SaveChangesAsync(ct);
        PublishInstanceChange(form.Id, templateId);
        return await formService.GetAsync(form.Id.ToString(), includeHtml: false, ct);
    }

    /// <summary>The form changed, and so did the template's instance list (count, versions in use).</summary>
    private void PublishInstanceChange(Guid formId, Guid templateId)
    {
        changes.Publish(new ChangeEvent(ChangeKind.FormUpdated, formId));
        changes.Publish(new ChangeEvent(ChangeKind.TemplateUpdated, templateId));
    }

    /// <summary>
    /// HTML of a template version with its default values filled in (admin preview); placeholders without a value stay.
    /// Safe for unsaved parameter lists: on duplicate names the first declaration wins.
    /// </summary>
    public static string PreviewHtml(string html, IReadOnlyList<TemplateParameter> parameters) =>
        TemplateRenderer.Render(html, DefaultValues(parameters));

    /// <summary>Declared names with a non-empty default; on duplicate names the first declaration wins.</summary>
    public static Dictionary<string, string> DefaultValues(IReadOnlyList<TemplateParameter> parameters)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in parameters)
            if (!string.IsNullOrEmpty(p.Default)) result.TryAdd(p.Name, p.Default);
        return result;
    }

    private (string Html, IReadOnlyList<FormField> Fields) Render(FormTemplateVersion version, IReadOnlyDictionary<string, string> values)
    {
        var html = TemplateRenderer.Render(version.Html, values);
        var errors = new Dictionary<string, string[]>();
        var analysis = formService.ValidateHtml(html, errors);
        if (analysis is null) throw new ValidationException(errors);
        return (html, analysis.Fields);
    }

    private FormHtmlAnalysis? ValidateTemplateHtml(string? html, IReadOnlyList<TemplateParameter> parameters,
        Dictionary<string, string[]> errors)
    {
        var analysis = formService.ValidateHtml(html, errors);
        if (analysis is null) return null;

        // A placeholder that differs from a declared name only in case would silently stay unreplaced.
        var declared = parameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var lookalikes = TemplateRenderer.Placeholders(html!)
            .Where(n => !declared.Contains(n) && declared.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (lookalikes.Count > 0)
            errors["html"] = [$"Placeholder names must match the parameter names exactly (case-sensitive): {string.Join(", ", lookalikes)}."];
        return analysis;
    }

    private static string? ValidateChangeNote(string? note, Dictionary<string, string[]> errors)
    {
        var n = note?.Trim();
        if (string.IsNullOrEmpty(n)) return null;
        if (n.Length > FormTemplateVersion.MaxChangeNoteLength)
            errors["changeNote"] = [$"Change note is longer than {FormTemplateVersion.MaxChangeNoteLength} characters."];
        return n;
    }

    private async Task<string?> ResolveSlugAsync(string? requested, string? title, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            string slug;
            do slug = SlugGenerator.FromTitle(title ?? "template");
            while (await templates.SlugExistsAsync(slug, ct));
            return slug;
        }
        var s = requested.Trim();
        if (!SlugGenerator.IsValid(s))
            errors["slug"] = [$"Slug may contain only a-z, 0-9 and single dashes, max {FormTemplate.MaxSlugLength} characters."];
        else if (await templates.SlugExistsAsync(s, ct))
            errors["slug"] = ["Slug is already in use."];
        return s;
    }

    private static bool SameContent(FormTemplateVersion latest, string html, IReadOnlyList<TemplateParameter> parameters) =>
        latest.Html == html && latest.Parameters.SequenceEqual(parameters);

    private async Task<FormTemplate> FindAsync(string idOrSlug, CancellationToken ct)
    {
        var template = Guid.TryParse(idOrSlug, out var id)
            ? await templates.GetByIdAsync(id, ct)
            : await templates.GetBySlugAsync(idOrSlug.Trim(), ct);
        return template ?? throw new NotFoundException($"Template '{idOrSlug}' was not found.");
    }

    private async Task<FormTemplateVersion> FindVersionAsync(FormTemplate template, int number, CancellationToken ct) =>
        await templates.GetVersionAsync(template.Id, number, ct)
        ?? throw new NotFoundException($"Template '{template.Slug}' has no version {number} (latest: {template.LatestVersion}).");

    private async Task<TemplateDetailsDto> ToDetailsAsync(FormTemplate t, bool includeHtml, CancellationToken ct)
    {
        var latest = await FindVersionAsync(t, t.LatestVersion, ct);
        var instances = await templates.ListInstancesAsync(t.Id, ct);
        var perVersion = instances.GroupBy(f => f.TemplateVersion ?? 0).ToDictionary(g => g.Key, g => g.Count());
        var versions = (await templates.ListVersionsAsync(t.Id, ct))
            .Select(v => new TemplateVersionSummaryDto(v.Number, v.CreatedAt, v.ChangeNote, perVersion.GetValueOrDefault(v.Number)))
            .ToList();
        return new TemplateDetailsDto(t.Id, t.Slug, t.Title, t.Description, t.LatestVersion, t.CreatedAt, t.UpdatedAt,
            latest.Parameters, latest.Fields, includeHtml ? latest.Html : null, versions,
            instances.OrderByDescending(f => f.CreatedAt)
                .Select(f => new TemplateInstanceDto(f.Id, f.Slug, f.Title, f.TemplateVersion ?? 0, f.IsOpen, urls.FillUrl(f.Slug), f.Parameters))
                .ToList());
    }

    private static TemplateVersionDto ToVersionDto(FormTemplateVersion v) =>
        new(v.TemplateId, v.Number, v.CreatedAt, v.ChangeNote, v.Parameters, v.Fields, v.Html);
}
