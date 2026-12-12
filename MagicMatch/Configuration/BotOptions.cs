namespace MagicMatch.Configuration;

/// <summary>
/// All bot settings, read from environment variables (see README).
/// </summary>
public sealed class BotOptions
{
    public string? AuthToken { get; init; }
    public string? PersistentDeviceId { get; init; }

    /// <summary>Optional client identity, copied from tinder.com's Network tab.</summary>
    public string? AppVersion { get; init; }
    public string? UserAgent { get; init; }

    public string Locale { get; init; } = "pt";
    public bool IsProduction { get; init; }
    public bool DryRun { get; init; }

    public string Message { get; init; } = "😊";
    public string MessageSeparator { get; init; } = ".";
    public int MatchesPageSize { get; init; } = 60;

    public int MinAge { get; init; } = 20;
    public int MaxAge { get; init; } = 50;
    public double MaxDistanceKm { get; init; } = 15.0;
    public int MinPhotos { get; init; } = 6;
    public int MinNameLength { get; init; } = 2;
    public bool RequireBio { get; init; }
    public string[] BioExcludeKeywords { get; init; } = [];

    /// <summary>Like back people from "Likes You" (Gold) before swiping.</summary>
    public bool LikeBack { get; init; } = true;
    public int MaxLikeBacksPerExecution { get; init; } = 50;

    public int RecsRequestsPerExecution { get; init; } = 3;
    public int MaxLikesPerExecution { get; init; } = int.MaxValue;
    public int MaxErrors { get; init; } = 3;

    public DelayRange RecsDelayMs { get; init; } = new(10000, 30000);
    public DelayRange MessagesDelayMs { get; init; } = new(3000, 7000);
    public DelayRange MatchesDelayMs { get; init; } = new(8000, 12000);
    public DelayRange BetweenExecutionsMinutes { get; init; } = new(30, 120);

    public static BotOptions FromEnvironment() => FromLookup(Environment.GetEnvironmentVariable);

    public static BotOptions FromLookup(Func<string, string?> env)
    {
        int Int(string key, int fallback) =>
            int.TryParse(env(key), out var v) ? v : fallback;

        double Double(string key, double fallback) =>
            double.TryParse(env(key), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

        bool Bool(string key) =>
            env(key)?.Trim().ToLowerInvariant() is "1" or "true" or "yes";

        bool BoolDefaultTrue(string key) =>
            env(key)?.Trim().ToLowerInvariant() is not ("0" or "false" or "no");

        string? Str(string key) =>
            string.IsNullOrWhiteSpace(env(key)) ? null : env(key)!.Trim();

        DelayRange Range(string prefix, string unit, DelayRange fallback) =>
            new DelayRange(Int($"{prefix}_MIN_{unit}", fallback.Min), Int($"{prefix}_MAX_{unit}", fallback.Max)).Normalize();

        var defaults = new BotOptions();

        var options = new BotOptions
        {
            AuthToken = Str("TINDER_AUTH_TOKEN"),
            PersistentDeviceId = Str("TINDER_PERSISTENT_DEVICE_ID"),
            AppVersion = Str("TINDER_APP_VERSION"),
            UserAgent = Str("TINDER_USER_AGENT"),
            Locale = Str("TINDER_LOCALE") ?? defaults.Locale,
            IsProduction = env("ENVIRONMENT") == "production",
            DryRun = Bool("TINDER_DRY_RUN"),

            Message = env("TINDER_MESSAGE") ?? defaults.Message,
            MessageSeparator = env("TINDER_MESSAGE_SEPARATOR") is { Length: > 0 } sep ? sep : defaults.MessageSeparator,
            MatchesPageSize = Math.Clamp(Int("TINDER_MATCHES_PAGE_SIZE", defaults.MatchesPageSize), 1, 100),

            MinAge = Int("TINDER_MIN_AGE", defaults.MinAge),
            MaxAge = Int("TINDER_MAX_AGE", defaults.MaxAge),
            MaxDistanceKm = Double("TINDER_MAX_DISTANCE_KM", defaults.MaxDistanceKm),
            MinPhotos = Int("TINDER_MIN_PHOTOS", defaults.MinPhotos),
            MinNameLength = Int("TINDER_MIN_NAME_LENGTH", defaults.MinNameLength),
            RequireBio = Bool("TINDER_REQUIRE_BIO"),
            BioExcludeKeywords = (env("TINDER_BIO_EXCLUDE_KEYWORDS") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(k => k.ToLowerInvariant())
                .Distinct()
                .ToArray(),

            LikeBack = BoolDefaultTrue("TINDER_LIKE_BACK"),
            MaxLikeBacksPerExecution = Math.Max(0, Int("TINDER_MAX_LIKE_BACKS_PER_EXECUTION", defaults.MaxLikeBacksPerExecution)),

            RecsRequestsPerExecution = Math.Max(1, Int("TINDER_RECS_REQUESTS_PER_EXECUTION", defaults.RecsRequestsPerExecution)),
            MaxLikesPerExecution = Int("TINDER_MAX_LIKES_PER_EXECUTION", 0) is > 0 and var maxLikes ? maxLikes : int.MaxValue,
            MaxErrors = Math.Max(1, Int("TINDER_MAX_ERRORS", defaults.MaxErrors)),

            RecsDelayMs = Range("TINDER_DELAY_RECS", "MS", defaults.RecsDelayMs),
            MessagesDelayMs = Range("TINDER_DELAY_MESSAGES", "MS", defaults.MessagesDelayMs),
            MatchesDelayMs = Range("TINDER_DELAY_MATCHES", "MS", defaults.MatchesDelayMs),
            BetweenExecutionsMinutes = Range("TINDER_DELAY_BETWEEN_EXECUTIONS", "MINUTES", defaults.BetweenExecutionsMinutes),
        };

        return options;
    }

    /// <summary>Returns configuration problems that must stop the bot before any request is made.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(AuthToken))
            errors.Add("TINDER_AUTH_TOKEN is not set. Copy TinderWeb/APIToken from tinder.com → DevTools → Application → Local Storage.");

        if (MinAge > MaxAge)
            errors.Add($"TINDER_MIN_AGE ({MinAge}) is greater than TINDER_MAX_AGE ({MaxAge}).");

        if (MaxDistanceKm <= 0)
            errors.Add($"TINDER_MAX_DISTANCE_KM must be positive (got {MaxDistanceKm}).");

        return errors;
    }
}

public readonly record struct DelayRange(int Min, int Max)
{
    public DelayRange Normalize() => Min <= Max ? this : new DelayRange(Max, Min);

    public int Next() => Random.Shared.Next(Math.Max(0, Min), Math.Max(0, Max) + 1);
}
