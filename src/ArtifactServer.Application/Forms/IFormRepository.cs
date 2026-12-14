using ArtifactServer.Domain.Forms;

namespace ArtifactServer.Application.Forms;

public interface IFormRepository
{
    Task<Form?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<Form?> GetBySlugAsync(string slug, CancellationToken ct);
    Task<bool> SlugExistsAsync(string slug, CancellationToken ct);
    Task<IReadOnlyList<(Form Form, int SubmissionCount)>> ListWithCountsAsync(CancellationToken ct);
    Task<int> CountSubmissionsAsync(Guid formId, CancellationToken ct);
    Task<Submission?> GetLatestSubmissionAsync(Guid formId, CancellationToken ct);
    void Add(Form form);
    void Remove(Form form);
    Task SaveChangesAsync(CancellationToken ct);
}
