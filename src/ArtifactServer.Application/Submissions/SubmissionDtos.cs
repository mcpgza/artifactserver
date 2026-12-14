namespace ArtifactServer.Application.Submissions;

public sealed record SubmissionDto(Guid Id, Guid FormId, DateTimeOffset SubmittedAt, IReadOnlyDictionary<string, string[]> Data);

public sealed record SubmitRequest(Dictionary<string, string[]>? Fields);

public sealed record SubmitResult(Guid SubmissionId, DateTimeOffset SubmittedAt);
