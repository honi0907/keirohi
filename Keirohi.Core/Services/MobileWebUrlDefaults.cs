namespace Keirohi_App.Services;

public static class MobileWebUrlDefaults
{
    public const string Default = "https://honi0907.github.io/keirohi/";

    public static string Normalize(string? raw)
    {
        var trimmed = raw?.Trim() ?? "";
        return trimmed.Length == 0 ? Default : trimmed;
    }

    public static bool TryCreateUri(string? raw, out Uri uri)
    {
        var normalized = Normalize(raw);
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var parsed))
        {
            uri = null!;
            return false;
        }

        if (parsed.Scheme is not ("http" or "https"))
        {
            uri = null!;
            return false;
        }

        uri = parsed;
        return true;
    }
}
