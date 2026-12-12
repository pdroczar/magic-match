using System.Text.Json;

namespace MagicMatch.Models;

/// <summary>One page of the "Likes You" list (<c>GET /v2/fast-match</c>).</summary>
public sealed class LikesYouPage
{
    public List<Result> Results { get; init; } = [];
    public string? NextPageToken { get; init; }

    /// <summary>Keys found in the response's data object; logged when no results parse, to spot shape changes.</summary>
    public IReadOnlyList<string> DataKeys { get; init; } = [];

    public static LikesYouPage Parse(string json, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : root;

        var keys = data.ValueKind == JsonValueKind.Object
            ? data.EnumerateObject().Select(p => p.Name).ToList()
            : [];

        var results = new List<Result>();
        if (data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("results", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            results = array.Deserialize<List<Result>>(options) ?? [];
        }

        string? next = null;
        foreach (var name in new[] { "next_page_token", "page_token" })
        {
            if (data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty(name, out var token) && token.ValueKind == JsonValueKind.String)
            {
                next = token.GetString();
                break;
            }
        }

        return new LikesYouPage { Results = results, NextPageToken = next, DataKeys = keys };
    }
}
