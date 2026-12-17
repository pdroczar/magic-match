namespace MagicMatch.Core;

/// <summary>
/// The repo is public, and so are its Actions logs: never log other people's names.
/// </summary>
public static class LogMask
{
    /// <summary>"Priscilla" → "P.", empty → "?".</summary>
    public static string Name(string? name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrEmpty(trimmed) ? "?" : char.ToUpperInvariant(trimmed[0]) + ".";
    }

    /// <summary>Replaces <paramref name="name"/> inside <paramref name="text"/> with its mask.</summary>
    public static string Text(string text, string? name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrEmpty(trimmed)
            ? text
            : System.Text.RegularExpressions.Regex.Replace(text, $@"(?<!\w){System.Text.RegularExpressions.Regex.Escape(trimmed)}(?!\w)", Name(trimmed));
    }
}
