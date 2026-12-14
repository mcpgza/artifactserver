using ArtifactServer.Application.Forms;
using ArtifactServer.Application.Submissions;
using ArtifactServer.Domain.Forms;
using Microsoft.EntityFrameworkCore;

namespace ArtifactServer.Infrastructure.Persistence;

internal sealed class FormRepository(AppDbContext db) : IFormRepository
{
    public Task<Form?> GetByIdAsync(Guid id, CancellationToken ct) => db.Forms.FirstOrDefaultAsync(f => f.Id == id, ct);

    public Task<Form?> GetBySlugAsync(string slug, CancellationToken ct) => db.Forms.FirstOrDefaultAsync(f => f.Slug == slug, ct);

    public Task<bool> SlugExistsAsync(string slug, CancellationToken ct) => db.Forms.AnyAsync(f => f.Slug == slug, ct);

    public async Task<IReadOnlyList<(Form Form, int SubmissionCount)>> ListWithCountsAsync(CancellationToken ct)
    {
        var forms = await db.Forms.AsNoTracking().OrderByDescending(f => f.CreatedAt).ToListAsync(ct);
        var counts = await db.Submissions.GroupBy(s => s.FormId)
            .Select(g => new { FormId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.FormId, x => x.Count, ct);
        return forms.Select(f => (f, counts.GetValueOrDefault(f.Id))).ToList();
    }

    public Task<int> CountSubmissionsAsync(Guid formId, CancellationToken ct) => db.Submissions.CountAsync(s => s.FormId == formId, ct);

    public Task<Submission?> GetLatestSubmissionAsync(Guid formId, CancellationToken ct) =>
        db.Submissions.AsNoTracking().Where(s => s.FormId == formId)
            .OrderByDescending(s => s.SubmittedAt).ThenByDescending(s => s.Id).FirstOrDefaultAsync(ct);

    public void Add(Form form) => db.Forms.Add(form);

    public void Remove(Form form) => db.Forms.Remove(form);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}

internal sealed class SubmissionRepository(AppDbContext db) : ISubmissionRepository
{
    public Task<Submission?> GetByIdAsync(Guid id, CancellationToken ct) => db.Submissions.FirstOrDefaultAsync(s => s.Id == id, ct);

    public async Task<(IReadOnlyList<Submission> Items, int Total)> ListAsync(
        Guid formId, DateTimeOffset? since, int offset, int limit, CancellationToken ct)
    {
        var q = db.Submissions.AsNoTracking().Where(s => s.FormId == formId);
        if (since is { } t) q = q.Where(s => s.SubmittedAt > t);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(s => s.SubmittedAt).ThenByDescending(s => s.Id)
            .Skip(offset).Take(limit).ToListAsync(ct);
        return (items, total);
    }

    public void Add(Submission submission) => db.Submissions.Add(submission);

    public void Remove(Submission submission) => db.Submissions.Remove(submission);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
