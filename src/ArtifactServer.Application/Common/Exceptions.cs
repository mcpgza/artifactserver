namespace ArtifactServer.Application.Common;

public sealed class NotFoundException(string message) : Exception(message);

public sealed class ValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("Validation failed: " + string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(", ", e.Value)}")))
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;

    public static ValidationException For(string key, string error) => new(new Dictionary<string, string[]> { [key] = [error] });
}

/// <summary>Raised when a submission is sent to a form that is closed.</summary>
public sealed class FormClosedException(string slug) : Exception($"Form '{slug}' is not accepting submissions.");

/// <summary>A concurrent write changed the same row first; the operation can be retried from a fresh read.</summary>
public sealed class ConcurrencyConflictException(Exception inner) : Exception("A concurrent update changed the same data.", inner);
