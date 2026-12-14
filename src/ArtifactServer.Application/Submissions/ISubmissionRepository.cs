using ArtifactServer.Domain.Forms;

namespace ArtifactServer.Application.Submissions;

public interface ISubmissionRepository
{
    Task<Submission?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<(IReadOnlyList<Submission> Items, int Total)> ListAsync(Guid formId, DateTimeOffset? since, int offset, int limit, CancellationToken ct);
    void Add(Submission submission);
    void Remove(Submission submission);
    Task SaveChangesAsync(CancellationToken ct);
}
