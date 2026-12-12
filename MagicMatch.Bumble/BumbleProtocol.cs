using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MagicMatch.Core;

namespace MagicMatch.Bumble;

/// <summary>A profile card as the bumble.com web app received it.</summary>
public sealed record BumbleProfile(string Id, string? Name, int? Age, double? DistanceKm, string? DistanceText, int PhotoCount, string? Bio)
{
    public ProfileFacts ToFacts() => new(Id, Name, Age, DistanceKm, PhotoCount, Bio);
}

public sealed record BumbleVote(string PersonId, bool IsLike);

/// <summary>
/// Reads the JSON the bumble.com web app exchanges with its own backend (<c>/mwebapi.phtml</c>).
/// The bot never builds or signs these requests: it only reads what the page itself sent and received.
/// The format is undocumented, so every read is defensive.
/// </summary>
public static partial class BumbleProtocol
{
    public const string EncountersMarker = "SERVER_GET_ENCOUNTERS";
    public const string VoteMarker = "SERVER_ENCOUNTERS_VOTE";

    private const double KmPerMile = 1.60934;

    /// <summary>Parses a <c>SERVER_GET_ENCOUNTERS</c> response into profiles, in deck order.</summary>
    public static List<BumbleProfile> ParseEncounters(string json, out IReadOnlyList<string> userKeys)
    {
        userKeys = [];
        var profiles = new List<BumbleProfile>();

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Array)
            return profiles;

        foreach (var part in body.EnumerateArray())
        {
            if (!part.TryGetProperty("client_encounters", out var encounters) ||
                !encounters.TryGetProperty("results", out var results) ||
                results.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var result in results.EnumerateArray())
            {
                if (!result.TryGetProperty("user", out var user) || user.ValueKind != JsonValueKind.Object)
                    continue;

                if (userKeys.Count == 0)
                    userKeys = user.EnumerateObject().Select(p => p.Name).ToList();

                var id = Str(user, "user_id");
                if (string.IsNullOrEmpty(id))
                    continue;

                var distanceText = Str(user, "distance_long") ?? Str(user, "distance_short");

                profiles.Add(new BumbleProfile(
                    Id: id,
                    Name: Str(user, "name"),
                    Age: user.TryGetProperty("age", out var age) && age.TryGetInt32(out var a) ? a : null,
                    DistanceKm: ParseDistanceKm(distanceText),
                    DistanceText: distanceText,
                    PhotoCount: CountPhotos(user),
                    Bio: FindBio(user)));
            }
        }

        return profiles;
    }

    /// <summary>Reads the vote the page itself sent (<c>SERVER_ENCOUNTERS_VOTE</c> request body).</summary>
    public static BumbleVote? ParseVoteRequest(string? postData)
    {
        if (string.IsNullOrWhiteSpace(postData)) return null;

        try
        {
            using var doc = JsonDocument.Parse(postData);
            if (!doc.RootElement.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var part in body.EnumerateArray())
            {
                if (!part.TryGetProperty("server_encounters_vote", out var vote)) continue;

                var personId = Str(vote, "person_id");
                if (string.IsNullOrEmpty(personId)) continue;

                // Bumble web: 2 = like, 3 = pass.
                var value = vote.TryGetProperty("vote", out var v) && v.TryGetInt32(out var n) ? n : 0;
                return new BumbleVote(personId, value == 2);
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>"3 miles away", "5 km away", "Less than a mile away" → km. Null when unknown.</summary>
    public static double? ParseDistanceKm(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var lower = text.ToLowerInvariant();
        if (lower.Contains("less than"))
            return lower.Contains("km") ? 1 : KmPerMile;

        var match = DistanceRegex().Match(lower);
        if (!match.Success) return null;

        var value = double.Parse(match.Groups["n"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        return match.Groups["unit"].Value.StartsWith("k") ? value : value * KmPerMile;
    }

    private static int CountPhotos(JsonElement user)
    {
        if (!user.TryGetProperty("albums", out var albums) || albums.ValueKind != JsonValueKind.Array)
            return 0;

        var count = 0;
        foreach (var album in albums.EnumerateArray())
        {
            if (album.TryGetProperty("photos", out var photos) && photos.ValueKind == JsonValueKind.Array)
                count += photos.GetArrayLength();
        }
        return count;
    }

    private static string? FindBio(JsonElement user)
    {
        if (!user.TryGetProperty("profile_fields", out var fields) || fields.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var field in fields.EnumerateArray())
        {
            var id = Str(field, "id") ?? "";
            if (id.Contains("aboutme", StringComparison.OrdinalIgnoreCase) || id.Contains("about_me", StringComparison.OrdinalIgnoreCase))
                return Str(field, "display_value");
        }
        return null;
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    [GeneratedRegex(@"(?<n>\d+(?:[.,]\d+)?)\s*(?<unit>km|kilomet|mi)")]
    private static partial Regex DistanceRegex();
}
