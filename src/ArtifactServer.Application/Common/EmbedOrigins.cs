namespace ArtifactServer.Application.Common;

/// <summary>Origin allowlist of the form embedding feature (ArtifactServerOptions.EmbedAllowedOrigins).</summary>
public static class EmbedOrigins
{
    /// <summary>Allowlist entry that lets any http(s) origin embed forms.</summary>
    public const string Any = "*";

    /// <summary>
    /// Canonical origin as a browser reports it (lowercase "scheme://host[:port]", default port omitted),
    /// or null when the value is not a bare http(s) origin (path, query, fragment or user info present).
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return null;
        if (uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0) return null;
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    /// <summary>
    /// The valid configured origins, normalized and de-duplicated; invalid entries are dropped.
    /// A "*" entry reduces the list to just "*" (any origin).
    /// </summary>
    public static IReadOnlyList<string> Parse(IEnumerable<string>? configured)
    {
        var entries = (configured ?? []).ToList();
        if (entries.Any(IsAny)) return [Any];
        return entries.Select(Normalize).OfType<string>().Distinct().ToList();
    }

    /// <summary>The configured entries that are neither valid origins nor "*" (reported at startup).</summary>
    public static IReadOnlyList<string> Invalid(IEnumerable<string>? configured) =>
        (configured ?? []).Where(c => !IsAny(c) && Normalize(c) is null).ToList();

    /// <summary>
    /// The allowed origin matching <paramref name="requested"/>, or null when it is not allowed.
    /// With "*" any valid http(s) origin matches.
    /// </summary>
    public static string? Match(string? requested, IReadOnlyList<string> allowed)
    {
        var origin = Normalize(requested);
        return origin is not null && (allowed.Contains(Any) || allowed.Contains(origin)) ? origin : null;
    }

    /// <summary>Content-Security-Policy value for the embed page: this server plus the allowed origins, or any with "*".</summary>
    public static string FrameAncestors(IReadOnlyList<string> allowed) =>
        allowed.Contains(Any) ? "frame-ancestors *"
        : allowed.Count == 0 ? "frame-ancestors 'self'"
        : "frame-ancestors 'self' " + string.Join(' ', allowed);

    private static bool IsAny(string? entry) => entry?.Trim() == Any;
}
