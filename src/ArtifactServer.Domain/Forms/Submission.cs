namespace ArtifactServer.Domain.Forms;

/// <summary>
/// One filled-in form. <see cref="Data"/> maps field name to the submitted values
/// (array, because checkboxes and multi-selects submit several values under one name).
/// </summary>
public sealed class Submission
{
    private Submission() { }

    public Guid Id { get; private set; }
    public Guid FormId { get; private set; }
    public DateTimeOffset SubmittedAt { get; private set; }
    public Dictionary<string, string[]> Data { get; private set; } = [];

    public static Submission Create(Guid formId, IReadOnlyDictionary<string, string[]> data, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        FormId = formId,
        SubmittedAt = now,
        Data = new Dictionary<string, string[]>(data),
    };
}
