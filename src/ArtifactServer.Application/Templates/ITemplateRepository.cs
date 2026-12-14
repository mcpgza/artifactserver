using ArtifactServer.Domain.Forms;
using ArtifactServer.Domain.Templates;

namespace ArtifactServer.Application.Templates;

public interface ITemplateRepository
{
    Task<FormTemplate?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<FormTemplate?> GetBySlugAsync(string slug, CancellationToken ct);
    Task<bool> SlugExistsAsync(string slug, CancellationToken ct);
    Task<IReadOnlyList<(FormTemplate Template, int InstanceCount)>> ListWithCountsAsync(CancellationToken ct);
    Task<FormTemplateVersion?> GetVersionAsync(Guid templateId, int number, CancellationToken ct);

    /// <summary>Version history without HTML, newest first.</summary>
    Task<IReadOnlyList<(int Number, DateTimeOffset CreatedAt, string? ChangeNote)>> ListVersionsAsync(Guid templateId, CancellationToken ct);

    /// <summary>Forms linked to the template (tracked, so they can be changed).</summary>
    Task<IReadOnlyList<Form>> ListInstancesAsync(Guid templateId, CancellationToken ct);
    void Add(FormTemplate template);
    void AddVersion(FormTemplateVersion version);
    void Remove(FormTemplate template);
    Task SaveChangesAsync(CancellationToken ct);
}
