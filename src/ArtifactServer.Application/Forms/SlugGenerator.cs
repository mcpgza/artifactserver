using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ArtifactServer.Application.Forms;

public static class SlugGenerator
{
    private const string SuffixAlphabet = "abcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>Lowercase ASCII, accents folded (á→a, ő→o), runs of other characters collapsed to '-'.</summary>
    public static string Normalize(string input, int maxLength = 60)
    {
        var decomposed = input.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastDash = true;
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                sb.Append(ch);
                lastDash = false;
            }
            else if (!lastDash)
            {
                sb.Append('-');
                lastDash = true;
            }
        }
        var slug = sb.ToString().Trim('-');
        if (slug.Length > maxLength) slug = slug[..maxLength].TrimEnd('-');
        return slug;
    }

    public static bool IsValid(string slug) =>
        slug.Length is > 0 and <= Domain.Forms.Form.MaxSlugLength && Normalize(slug, Domain.Forms.Form.MaxSlugLength) == slug;

    /// <summary>Random suffix so a public link cannot be guessed from the form title alone.</summary>
    public static string RandomSuffix(int length = 6) =>
        string.Create(length, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++) span[i] = SuffixAlphabet[RandomNumberGenerator.GetInt32(SuffixAlphabet.Length)];
        });

    public static string FromTitle(string title)
    {
        var baseSlug = Normalize(title);
        if (baseSlug.Length == 0) baseSlug = "form";
        return $"{baseSlug}-{RandomSuffix()}";
    }
}
