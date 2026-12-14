namespace ArtifactServer.Domain.Forms;

/// <summary>
/// A field detected in the uploaded form HTML. Informational only: it helps consumers (people, Claude)
/// interpret submission data; submissions are not rejected for keys that are not listed here.
/// </summary>
public sealed record FormField(
    string Name,
    string Type,
    string? Label,
    bool Required,
    bool Multiple,
    IReadOnlyList<string> Options);
