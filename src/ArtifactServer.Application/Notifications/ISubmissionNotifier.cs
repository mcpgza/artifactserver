namespace ArtifactServer.Application.Notifications;

/// <summary>An accepted submission, as handed to notification channels.</summary>
public sealed record SubmissionReceived(
    Guid FormId,
    string FormSlug,
    string FormTitle,
    Guid SubmissionId,
    DateTimeOffset SubmittedAt,
    IReadOnlyDictionary<string, string[]> Data,
    string FillUrl,
    string AdminUrl);

/// <summary>
/// Announces accepted submissions. Implementations must not block and must not throw:
/// the submission is already stored when this is called.
/// </summary>
public interface ISubmissionNotifier
{
    void Notify(SubmissionReceived submission);
}
