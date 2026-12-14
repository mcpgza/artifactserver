using ArtifactServer.Domain.Forms;

namespace ArtifactServer.Application.Forms;

public sealed record FormHtmlAnalysis(int FormCount, IReadOnlyList<FormField> Fields, string? DocumentTitle);

/// <summary>Parses uploaded form HTML and extracts the submittable fields.</summary>
public interface IFormHtmlAnalyzer
{
    FormHtmlAnalysis Analyze(string html);
}
