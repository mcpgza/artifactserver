using ArtifactServer.Application.Templates;
using ArtifactServer.Domain.Forms;
using ArtifactServer.Domain.Templates;
using Microsoft.EntityFrameworkCore;

namespace ArtifactServer.Infrastructure.Persistence;

internal sealed class TemplateRepository(AppDbContext db) : ITemplateRepository
{
    public Task<FormTemplate?> GetByIdAsync(Guid id, CancellationToken ct) => db.Templates.FirstOrDefaultAsync(t => t.Id == id, ct);

    public Task<FormTemplate?> GetBySlugAsync(string slug, CancellationToken ct) => db.Templates.FirstOrDefaultAsync(t => t.Slug == slug, ct);

    public Task<bool> SlugExistsAsync(string slug, CancellationToken ct) => db.Templates.AnyAsync(t => t.Slug == slug, ct);

    public async Task<IReadOnlyList<(FormTemplate Template, int InstanceCount)>> ListWithCountsAsync(CancellationToken ct)
    {
        var templates = await db.Templates.AsNoTracking().OrderByDescending(t => t.UpdatedAt).ToListAsync(ct);
        var counts = await db.Forms.Where(f => f.TemplateId != null).GroupBy(f => f.TemplateId!.Value)
            .Select(g => new { TemplateId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TemplateId, x => x.Count, ct);
        return templates.Select(t => (t, counts.GetValueOrDefault(t.Id))).ToList();
    }

    public Task<FormTemplateVersion?> GetVersionAsync(Guid templateId, int number, CancellationToken ct) =>
        db.TemplateVersions.AsNoTracking().FirstOrDefaultAsync(v => v.TemplateId == templateId && v.Number == number, ct);

    public async Task<IReadOnlyList<(int Number, DateTimeOffset CreatedAt, string? ChangeNote)>> ListVersionsAsync(
        Guid templateId, CancellationToken ct)
    {
        var rows = await db.TemplateVersions.AsNoTracking().Where(v => v.TemplateId == templateId)
            .OrderByDescending(v => v.Number)
            .Select(v => new { v.Number, v.CreatedAt, v.ChangeNote })
            .ToListAsync(ct);
        return rows.Select(r => (r.Number, r.CreatedAt, r.ChangeNote)).ToList();
    }

    public async Task<IReadOnlyList<Form>> ListInstancesAsync(Guid templateId, CancellationToken ct) =>
        await db.Forms.Where(f => f.TemplateId == templateId).ToListAsync(ct);

    public void Add(FormTemplate template) => db.Templates.Add(template);

    public void AddVersion(FormTemplateVersion version) => db.TemplateVersions.Add(version);

    public void Remove(FormTemplate template) => db.Templates.Remove(template);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
