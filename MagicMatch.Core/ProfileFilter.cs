namespace MagicMatch.Core;

/// <summary>Who to like. Shared by every bot; each bot reads it from its own env prefix.</summary>
public sealed record ProfileCriteria
{
    public int MinAge { get; init; } = 20;
    public int MaxAge { get; init; } = 50;
    public double MaxDistanceKm { get; init; } = 15.0;
    public int MinPhotos { get; init; } = 6;
    public int MinNameLength { get; init; } = 2;
    public bool RequireBio { get; init; }
    public string[] BioExcludeKeywords { get; init; } = [];

    /// <summary>Reads <c>{prefix}_MIN_AGE</c>, <c>{prefix}_MAX_AGE</c>, … falling back to <paramref name="defaults"/>.</summary>
    public static ProfileCriteria FromEnv(Env env, string prefix, ProfileCriteria? defaults = null)
    {
        var d = defaults ?? new ProfileCriteria();
        return new ProfileCriteria
        {
            MinAge = env.Int($"{prefix}_MIN_AGE", d.MinAge),
            MaxAge = env.Int($"{prefix}_MAX_AGE", d.MaxAge),
            MaxDistanceKm = env.Double($"{prefix}_MAX_DISTANCE_KM", d.MaxDistanceKm),
            MinPhotos = env.Int($"{prefix}_MIN_PHOTOS", d.MinPhotos),
            MinNameLength = env.Int($"{prefix}_MIN_NAME_LENGTH", d.MinNameLength),
            RequireBio = env.Raw($"{prefix}_REQUIRE_BIO") is null ? d.RequireBio : env.Bool($"{prefix}_REQUIRE_BIO"),
            BioExcludeKeywords = env.Raw($"{prefix}_BIO_EXCLUDE_KEYWORDS") is null ? d.BioExcludeKeywords : env.Keywords($"{prefix}_BIO_EXCLUDE_KEYWORDS"),
        };
    }

    public IEnumerable<string> Validate(string prefix)
    {
        if (MinAge > MaxAge)
            yield return $"{prefix}_MIN_AGE ({MinAge}) is greater than {prefix}_MAX_AGE ({MaxAge}).";
        if (MaxDistanceKm <= 0)
            yield return $"{prefix}_MAX_DISTANCE_KM must be positive (got {MaxDistanceKm}).";
    }
}

/// <summary>What a bot knows about a profile card, normalized across apps.</summary>
public sealed record ProfileFacts(string? Id, string? Name, int? Age, double? DistanceKm, int PhotoCount, string? Bio);

public sealed record ProfileDecision(bool Like, string Reason);

/// <summary>Like/pass decision with a human-readable reason. Pure logic, no I/O.</summary>
public sealed class ProfileFilter(ProfileCriteria criteria)
{
    public ProfileCriteria Criteria { get; } = criteria;

    public ProfileDecision Evaluate(ProfileFacts p)
    {
        static ProfileDecision Pass(string reason) => new(false, reason);

        if (string.IsNullOrEmpty(p.Id))
            return Pass("missing user");

        if ((p.Name?.Trim().Length ?? 0) < Criteria.MinNameLength)
            return Pass($"name shorter than {Criteria.MinNameLength}");

        if (p.Age is null)
            return Pass("age hidden");

        if (p.Age < Criteria.MinAge || p.Age > Criteria.MaxAge)
            return Pass($"age {p.Age} outside {Criteria.MinAge}-{Criteria.MaxAge}");

        // Unknown distance is allowed: some apps only send it as text, or not at all.
        if (p.DistanceKm is { } km && km > Criteria.MaxDistanceKm)
            return Pass($"distance {km:F1} km > {Criteria.MaxDistanceKm} km");

        if (p.PhotoCount < Criteria.MinPhotos)
            return Pass($"{p.PhotoCount} photos < {Criteria.MinPhotos}");

        var bio = p.Bio?.Trim() ?? string.Empty;

        if (Criteria.RequireBio && bio.Length == 0)
            return Pass("empty bio");

        if (Criteria.BioExcludeKeywords.Length > 0)
        {
            var lower = bio.ToLowerInvariant();
            var keyword = Criteria.BioExcludeKeywords.FirstOrDefault(lower.Contains);
            if (keyword is not null)
                return Pass($"bio contains excluded keyword \"{keyword}\"");
        }

        return new ProfileDecision(true, "meets criteria");
    }

    public static int? CalculateAge(DateTime? birthDate, DateTime today)
    {
        if (birthDate is null) return null;
        var age = today.Year - birthDate.Value.Year;
        if (birthDate.Value.Date > today.AddYears(-age)) age--;
        return age;
    }
}
