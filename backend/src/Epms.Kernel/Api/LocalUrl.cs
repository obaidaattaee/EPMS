namespace Epms.Kernel.Api;

/// <summary>
/// Open-redirect guard for sign-in return URLs: only a same-origin path survives, anything else becomes "/". Rejects scheme-relative
/// ("//x", "/\x"), absolute URLs, backslashes, control characters and whitespace (raw or percent-encoded: browsers strip "\t" and "\n",
/// so "/\t/evil" would become "//evil"), and over-long values. Validate when storing a return URL, not only when redirecting.
/// </summary>
public static class LocalUrl
{
    public const int MaxLength = 2000;

    public static string Safe(string? url, IReadOnlyCollection<string>? allowedPrefixes = null)
    {
        if (!IsSafe(url)) return "/";
        if (allowedPrefixes is null || allowedPrefixes.Count == 0) return url!;
        var path = url!.Split('?', '#')[0];
        return path == "/" || allowedPrefixes.Any(p => path == p || path.StartsWith(p.TrimEnd('/') + "/", StringComparison.Ordinal)) ? url : "/";
    }

    public static bool IsSafe(string? url)
    {
        if (string.IsNullOrEmpty(url) || url.Length > MaxLength || url[0] != '/') return false;
        if (!Clean(url)) return false;
        string decoded;
        try { decoded = Uri.UnescapeDataString(url); } catch (UriFormatException) { return false; }
        if (!Clean(decoded)) return false;
        return Uri.TryCreate(url, UriKind.Relative, out _);
    }

    private static bool Clean(string s)
    {
        if (s.Length > 1 && (s[1] == '/' || s[1] == '\\')) return false;
        foreach (var c in s)
            if (c <= ' ' || c == '\u007f' || c == '\\' || char.IsWhiteSpace(c) || char.IsControl(c)) return false;
        return true;
    }
}
