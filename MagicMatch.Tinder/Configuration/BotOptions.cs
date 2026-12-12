using MagicMatch.Core;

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

    /// <summary>Who to like (TINDER_MIN_AGE, TINDER_MAX_AGE, …), shared logic in MagicMatch.Core.</summary>
    public ProfileCriteria Criteria { get; init; } = new();
    public int MinAge => Criteria.MinAge;
    public int MaxAge => Criteria.MaxAge;
    public double MaxDistanceKm => Criteria.MaxDistanceKm;
    public int MinPhotos => Criteria.MinPhotos;
    public int MinNameLength => Criteria.MinNameLength;
    public bool RequireBio => Criteria.RequireBio;
    public string[] BioExcludeKeywords => Criteria.BioExcludeKeywords;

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

    public static BotOptions FromLookup(Func<string, string?> lookup)
    {
        var env = new Env(lookup);
        var defaults = new BotOptions();

        return new BotOptions
        {
            AuthToken = env.Str("TINDER_AUTH_TOKEN"),
            PersistentDeviceId = env.Str("TINDER_PERSISTENT_DEVICE_ID"),
            AppVersion = env.Str("TINDER_APP_VERSION"),
            UserAgent = env.Str("TINDER_USER_AGENT"),
            Locale = env.Str("TINDER_LOCALE") ?? defaults.Locale,
            IsProduction = env.Raw("ENVIRONMENT") == "production",
            DryRun = env.Bool("TINDER_DRY_RUN"),

            Message = env.Raw("TINDER_MESSAGE") ?? defaults.Message,
            MessageSeparator = env.Raw("TINDER_MESSAGE_SEPARATOR") is { Length: > 0 } sep ? sep : defaults.MessageSeparator,
            MatchesPageSize = Math.Clamp(env.Int("TINDER_MATCHES_PAGE_SIZE", defaults.MatchesPageSize), 1, 100),

            Criteria = ProfileCriteria.FromEnv(env, "TINDER"),

            LikeBack = env.BoolDefaultTrue("TINDER_LIKE_BACK"),
            MaxLikeBacksPerExecution = Math.Max(0, env.Int("TINDER_MAX_LIKE_BACKS_PER_EXECUTION", defaults.MaxLikeBacksPerExecution)),

            RecsRequestsPerExecution = Math.Max(1, env.Int("TINDER_RECS_REQUESTS_PER_EXECUTION", defaults.RecsRequestsPerExecution)),
            MaxLikesPerExecution = env.Int("TINDER_MAX_LIKES_PER_EXECUTION", 0) is > 0 and var maxLikes ? maxLikes : int.MaxValue,
            MaxErrors = Math.Max(1, env.Int("TINDER_MAX_ERRORS", defaults.MaxErrors)),

            RecsDelayMs = env.Range("TINDER_DELAY_RECS", "MS", defaults.RecsDelayMs),
            MessagesDelayMs = env.Range("TINDER_DELAY_MESSAGES", "MS", defaults.MessagesDelayMs),
            MatchesDelayMs = env.Range("TINDER_DELAY_MATCHES", "MS", defaults.MatchesDelayMs),
            BetweenExecutionsMinutes = env.Range("TINDER_DELAY_BETWEEN_EXECUTIONS", "MINUTES", defaults.BetweenExecutionsMinutes),
        };
    }

    /// <summary>Returns configuration problems that must stop the bot before any request is made.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(AuthToken))
            errors.Add("TINDER_AUTH_TOKEN is not set. Copy TinderWeb/APIToken from tinder.com → DevTools → Application → Local Storage.");

        errors.AddRange(Criteria.Validate("TINDER"));

        return errors;
    }
}
