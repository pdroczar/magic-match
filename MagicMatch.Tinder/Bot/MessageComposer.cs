namespace MagicMatch.Bot;

public static class MessageComposer
{
    /// <summary>
    /// TINDER_MESSAGE may hold several openers, one per line; one is picked at random per match,
    /// so not every match gets the identical text.
    /// </summary>
    public static string PickVariant(string template, Random? random = null)
    {
        var variants = template
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(v => v.Length > 0)
            .ToArray();

        return variants.Length switch
        {
            0 => template,
            1 => variants[0],
            _ => variants[(random ?? Random.Shared).Next(variants.Length)]
        };
    }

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
