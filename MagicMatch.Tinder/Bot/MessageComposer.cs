namespace MagicMatch.Bot;

public static class MessageComposer
{
    /// <summary>
    /// Fills <c>{{NAME}}</c> and splits the template into separate chat messages on <paramref name="separator"/>.
    /// </summary>
    public static IReadOnlyList<string> Compose(string template, string? name, string separator)
    {
        var text = template.Replace("{{NAME}}", name?.Trim() ?? string.Empty);

        var parts = text
            .Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.Length > 0)
            .ToList();

        if (parts.Count == 0 && !string.IsNullOrWhiteSpace(text))
            parts.Add(text.Trim());

        return parts;
    }
}
