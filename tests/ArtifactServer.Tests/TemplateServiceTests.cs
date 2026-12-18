using ArtifactServer.Application.Common;
using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Notifications;
using ArtifactServer.Application.Templates;
using ArtifactServer.Domain.Forms;
using ArtifactServer.Domain.Templates;
using ArtifactServer.Infrastructure.Html;
using Microsoft.Extensions.Options;

namespace ArtifactServer.Tests;

public class TemplateServiceTests
{
    private const string V1Html = """
        <!DOCTYPE html><html><head><title>{{event}}</title></head><body>
        <h1>{{event}}</h1><p>{{ venue }}</p>
        <form><label for="name">Name</label><input id="name" name="name" required><button>Send</button></form>
        </body></html>
        """;

    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
    private readonly Store _store = new();
    private readonly ChangeFeed _changes = new();
    private readonly List<ChangeEvent> _published = [];
    private readonly FormService _forms;
    private readonly TemplateService _templates;

    public TemplateServiceTests()
    {
        var options = Options.Create(new ArtifactServerOptions());
        _forms = new FormService(_store, new AngleSharpFormHtmlAnalyzer(), new Urls(), options, _clock, _changes);
        _templates = new TemplateService(_store, _store, _forms, new Urls(), _clock, _changes);
        _changes.Subscribe(_published.Add);
    }

    private Task<TemplateDetailsDto> CreateV1() => _templates.CreateAsync(new CreateTemplateRequest(
        "Event signup", V1Html,
        [new("event", Required: true, Label: "Event name"), new("venue", Default: "Main hall")],
        Slug: "event-signup", ChangeNote: "first"));

    [Fact]
    public async Task Create_makes_version_1_with_fields_and_parameters()
    {
        var t = await CreateV1();

        Assert.Equal(1, t.LatestVersion);
        Assert.Equal(["event", "venue"], t.Parameters.Select(p => p.Name));
        Assert.Equal("name", Assert.Single(t.Fields).Name);
        var v = Assert.Single(t.Versions);
        Assert.Equal((1, "first"), (v.Number, v.ChangeNote));
    }

    [Fact]
    public async Task Instance_gets_rendered_html_resolved_values_and_template_link()
    {
        await CreateV1();
        var form = await _templates.InstantiateAsync("event-signup", new(Parameters: new Dictionary<string, string?> { ["event"] = "Q&A day" }));

        Assert.Equal("Event signup", form.Title);
        Assert.Equal(1, form.TemplateVersion);
        Assert.Equal(new Dictionary<string, string> { ["event"] = "Q&A day", ["venue"] = "Main hall" }, form.Parameters);
        var html = (await _forms.GetAsync(form.Id.ToString(), includeHtml: true)).Html!;
        Assert.Contains("<h1>Q&amp;A day</h1><p>Main hall</p>", html);
        Assert.DoesNotContain("{{", html);
    }

    [Fact]
    public async Task Public_form_hands_parameters_to_the_page()
    {
        await CreateV1();
        var form = await _templates.InstantiateAsync("event-signup", new(Parameters: new Dictionary<string, string?> { ["event"] = "X" }));

        var pub = await _forms.GetPublicAsync(form.Slug);
        Assert.Equal("X", pub!.Parameters!["event"]);
    }

    [Fact]
    public async Task Instantiation_without_required_value_fails()
    {
        await CreateV1();
        var e = await Assert.ThrowsAsync<ValidationException>(() => _templates.InstantiateAsync("event-signup", new()));
        Assert.Contains("'event' is required", e.Errors["parameters"][0]);
    }

    [Fact]
    public async Task Content_change_adds_a_version_and_instances_stay_until_upgraded()
    {
        await CreateV1();
        var form = await _templates.InstantiateAsync("event-signup", new(Parameters: new Dictionary<string, string?> { ["event"] = "Day" }));

        var v2 = await _templates.UpdateAsync("event-signup", new(
            Html: V1Html.Replace("<p>{{ venue }}</p>", "<p>{{venue}} ({{seats}} seats)</p>"),
            Parameters: [new("event", Required: true), new("seats", "number", Default: "40")],
            ChangeNote: "seats instead of venue"));

        Assert.Equal(2, v2.LatestVersion);
        Assert.Equal(1, (await _forms.GetAsync(form.Slug, false)).TemplateVersion);
        Assert.Equal([(2, 0), (1, 1)], v2.Versions.Select(v => (v.Number, v.InstanceCount)));

        var upgraded = await _templates.UpgradeFormAsync(form.Slug, new());

        Assert.Equal(2, upgraded.TemplateVersion);
        // "venue" is not declared by v2: its value is dropped and its placeholder stays literal.
        Assert.Equal(new Dictionary<string, string> { ["event"] = "Day", ["seats"] = "40" }, upgraded.Parameters);
        Assert.Contains("<p>{{venue}} (40 seats)</p>", (await _forms.GetAsync(form.Slug, true)).Html);
    }

    [Fact]
    public async Task Unchanged_content_creates_no_version()
    {
        await CreateV1();
        var t = await _templates.UpdateAsync("event-signup", new(Html: V1Html, Title: "Renamed"));

        Assert.Equal(1, t.LatestVersion);
        Assert.Equal("Renamed", t.Title);
    }

    [Fact]
    public async Task Upgrade_can_change_only_parameter_values_and_pin_an_older_version()
    {
        await CreateV1();
        await _templates.UpdateAsync("event-signup", new(ChangeNote: "v2", Html: V1Html + "<!-- v2 -->"));
        var form = await _templates.InstantiateAsync("event-signup", new(Parameters: new Dictionary<string, string?> { ["event"] = "A" }));
        Assert.Equal(2, form.TemplateVersion);

        var back = await _templates.UpgradeFormAsync(form.Slug, new(1, new Dictionary<string, string?> { ["venue"] = "Annex" }));

        Assert.Equal(1, back.TemplateVersion);
        Assert.Equal(new Dictionary<string, string> { ["event"] = "A", ["venue"] = "Annex" }, back.Parameters);
    }

    [Fact]
    public async Task Instance_html_cannot_be_replaced_until_detached()
    {
        await CreateV1();
        var form = await _templates.InstantiateAsync("event-signup", new(Parameters: new Dictionary<string, string?> { ["event"] = "A" }));
        const string own = "<form><input name=\"x\"></form>";

        var e = await Assert.ThrowsAsync<ValidationException>(() => _forms.UpdateAsync(form.Slug, new(Html: own)));
        Assert.Contains("instance of a template", e.Errors["html"][0]);

        var detached = await _templates.DetachFormAsync(form.Slug);
        Assert.Null(detached.TemplateId);
        Assert.Equal("A", detached.Parameters!["event"]);
        await _forms.UpdateAsync(form.Slug, new(Html: own));
        await Assert.ThrowsAsync<ValidationException>(() => _templates.UpgradeFormAsync(form.Slug, new()));
    }

    [Fact]
    public async Task Deleting_a_template_detaches_its_forms()
    {
        await CreateV1();
        var form = await _templates.InstantiateAsync("event-signup", new(Parameters: new Dictionary<string, string?> { ["event"] = "A" }));

        await _templates.DeleteAsync("event-signup");

        var after = await _forms.GetAsync(form.Slug, true);
        Assert.Null(after.TemplateId);
        Assert.Contains("<h1>A</h1>", after.Html);
        await Assert.ThrowsAsync<NotFoundException>(() => _templates.GetAsync("event-signup", false));
    }

    [Fact]
    public async Task Placeholder_differing_from_a_parameter_only_in_case_is_rejected()
    {
        var e = await Assert.ThrowsAsync<ValidationException>(() => _templates.CreateAsync(new CreateTemplateRequest(
            "T", "<form><input name=\"a\"></form>{{Event}}", [new("event")])));
        Assert.Contains("Event", e.Errors["html"][0]);
    }

    [Fact]
    public async Task Unknown_version_is_not_found()
    {
        await CreateV1();
        await Assert.ThrowsAsync<NotFoundException>(() => _templates.InstantiateAsync("event-signup",
            new(Version: 7, Parameters: new Dictionary<string, string?> { ["event"] = "A" })));
    }

    [Fact]
    public void Preview_tolerates_unsaved_duplicate_names_and_keeps_the_first_default()
    {
        var html = TemplateService.PreviewHtml("<p>{{a}} {{b}}</p>",
            [new("a", Default: "first"), new("a", Default: "second"), new("b")]);
        Assert.Equal("<p>first {{b}}</p>", html);
    }

    [Fact]
    public async Task Instance_changes_are_published_for_the_form_and_its_template()
    {
        var t = await CreateV1();
        var form = await _templates.InstantiateAsync("event-signup", new(Parameters: new Dictionary<string, string?> { ["event"] = "A" }));
        Assert.Equal([new ChangeEvent(ChangeKind.TemplateUpdated, t.Id), new ChangeEvent(ChangeKind.FormUpdated, form.Id),
            new ChangeEvent(ChangeKind.TemplateUpdated, t.Id)], _published);

        _published.Clear();
        await _templates.UpgradeFormAsync(form.Id.ToString(), new(null, new Dictionary<string, string?> { ["event"] = "B" }));
        Assert.Equal([new ChangeEvent(ChangeKind.FormUpdated, form.Id), new ChangeEvent(ChangeKind.TemplateUpdated, t.Id)], _published);

        _published.Clear();
        await _forms.DeleteAsync(form.Id.ToString());
        Assert.Equal([new ChangeEvent(ChangeKind.FormDeleted, form.Id), new ChangeEvent(ChangeKind.TemplateUpdated, t.Id)], _published);
    }

    [Fact]
    public async Task Deleting_a_template_publishes_its_deletion_and_the_detached_forms()
    {
        var t = await CreateV1();
        var form = await _templates.InstantiateAsync("event-signup", new(Parameters: new Dictionary<string, string?> { ["event"] = "A" }));
        _published.Clear();
        await _templates.DeleteAsync("event-signup");
        Assert.Equal([new ChangeEvent(ChangeKind.TemplateDeleted, t.Id), new ChangeEvent(ChangeKind.FormUpdated, form.Id)], _published);
    }

    [Fact]
    public async Task Rejected_update_publishes_nothing()
    {
        await CreateV1();
        var form = await _templates.InstantiateAsync("event-signup", new(Parameters: new Dictionary<string, string?> { ["event"] = "A" }));
        _published.Clear();
        await Assert.ThrowsAsync<ValidationException>(() => _forms.UpdateAsync(form.Id.ToString(), new(Html: "<form></form>")));
        Assert.Empty(_published);
    }

    [Fact]
    public async Task Live_state_changes_version_with_the_definition_and_shows_the_latest_only_when_shared()
    {
        await CreateV1();
        var form = await _templates.InstantiateAsync("event-signup", new(Parameters: new Dictionary<string, string?> { ["event"] = "A" }));
        _store.Latest = Submission.Create(form.Id, new Dictionary<string, string[]> { ["name"] = ["Ann"] }, _clock.GetUtcNow());

        var before = await _forms.GetLiveStateAsync(form.Id);
        Assert.True(before.Exists);
        Assert.Null(before.LatestId);
        Assert.Equal(before.Version, (await _forms.GetPublicAsync(form.Slug))!.Version);

        _clock.Now = _clock.Now.AddSeconds(1);
        await _forms.UpdateAsync(form.Id.ToString(), new(ShareLatestSubmission: true));
        var after = await _forms.GetLiveStateAsync(form.Id);
        Assert.NotEqual(before.Version, after.Version);
        Assert.Equal(_store.Latest.Id, after.LatestId);
        Assert.Equal(["Ann"], after.Latest!.Data["name"]);

        await _forms.DeleteAsync(form.Id.ToString());
        Assert.Equal(LiveFormStateDto.Deleted, await _forms.GetLiveStateAsync(form.Id));
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Urls : IPublicUrlProvider
    {
        public string FillUrl(string slug) => $"http://localhost/f/{slug}";
        public string AdminFormUrl(Guid formId) => $"http://localhost/admin/forms/{formId}";
        public string ChatUrl(string token) => $"http://localhost/c/{token}";
        public string AdminChatUrl(Guid chatId) => $"http://localhost/admin/chats/{chatId}";
    }

    /// <summary>In-memory forms and templates; one instance serves both repositories, like the shared DbContext.</summary>
    private sealed class Store : IFormRepository, ITemplateRepository
    {
        private readonly List<Form> _forms = [];
        private readonly List<FormTemplate> _templates = [];
        private readonly List<FormTemplateVersion> _versions = [];

        Task<Form?> IFormRepository.GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(_forms.FirstOrDefault(f => f.Id == id));
        Task<Form?> IFormRepository.GetBySlugAsync(string slug, CancellationToken ct) => Task.FromResult(_forms.FirstOrDefault(f => f.Slug == slug));
        Task<bool> IFormRepository.SlugExistsAsync(string slug, CancellationToken ct) => Task.FromResult(_forms.Any(f => f.Slug == slug));
        public Task<IReadOnlyList<(Form Form, int SubmissionCount)>> ListWithCountsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<(Form, int)>>(_forms.Select(f => (f, 0)).ToList());
        public Task<int> CountSubmissionsAsync(Guid formId, CancellationToken ct) => Task.FromResult(0);
        public Submission? Latest { get; set; }
        public Task<Submission?> GetLatestSubmissionAsync(Guid formId, CancellationToken ct) =>
            Task.FromResult(Latest?.FormId == formId ? Latest : null);
        public void Add(Form form) => _forms.Add(form);
        public void Remove(Form form) => _forms.Remove(form);

        Task<FormTemplate?> ITemplateRepository.GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(_templates.FirstOrDefault(t => t.Id == id));
        Task<FormTemplate?> ITemplateRepository.GetBySlugAsync(string slug, CancellationToken ct) => Task.FromResult(_templates.FirstOrDefault(t => t.Slug == slug));
        Task<bool> ITemplateRepository.SlugExistsAsync(string slug, CancellationToken ct) => Task.FromResult(_templates.Any(t => t.Slug == slug));
        Task<IReadOnlyList<(FormTemplate Template, int InstanceCount)>> ITemplateRepository.ListWithCountsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<(FormTemplate, int)>>(_templates.Select(t => (t, _forms.Count(f => f.TemplateId == t.Id))).ToList());
        public Task<FormTemplateVersion?> GetVersionAsync(Guid templateId, int number, CancellationToken ct) =>
            Task.FromResult(_versions.FirstOrDefault(v => v.TemplateId == templateId && v.Number == number));
        public Task<IReadOnlyList<(int Number, DateTimeOffset CreatedAt, string? ChangeNote)>> ListVersionsAsync(Guid templateId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<(int, DateTimeOffset, string?)>>(_versions.Where(v => v.TemplateId == templateId)
                .OrderByDescending(v => v.Number).Select(v => (v.Number, v.CreatedAt, v.ChangeNote)).ToList());
        public Task<IReadOnlyList<Form>> ListInstancesAsync(Guid templateId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Form>>(_forms.Where(f => f.TemplateId == templateId).ToList());
        public void Add(FormTemplate template) => _templates.Add(template);
        public void AddVersion(FormTemplateVersion version) => _versions.Add(version);
        public void Remove(FormTemplate template)
        {
            _templates.Remove(template);
            _versions.RemoveAll(v => v.TemplateId == template.Id);
        }

        public Task SaveChangesAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
