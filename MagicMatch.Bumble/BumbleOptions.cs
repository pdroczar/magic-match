using MagicMatch.Core;

namespace MagicMatch.Bumble;

public sealed class BumbleOptions
{
    /// <summary>Value of the <c>session</c> cookie from bumble.com (DevTools → Application → Cookies).</summary>
    public string? Session { get; init; }

    public bool IsProduction { get; init; }
    public bool DryRun { get; init; }
    public bool Headless { get; init; } = true;

    /// <summary>BUMBLE_* criteria; anything not set falls back to the TINDER_* value, so one set of filters drives both bots.</summary>
    public ProfileCriteria Criteria { get; init; } = new();

    public int MaxLikesPerExecution { get; init; } = 20;
    public int MaxProfilesPerExecution { get; init; } = 40;
    public DelayRange VoteDelayMs { get; init; } = new(8000, 20000);
    public int VoteTimeoutMs { get; init; } = 10000;

    public static BumbleOptions FromEnvironment() => FromLookup(Environment.GetEnvironmentVariable);

    public static BumbleOptions FromLookup(Func<string, string?> lookup)
    {
        var env = new Env(lookup);
        var defaults = new BumbleOptions();
        var tinderCriteria = ProfileCriteria.FromEnv(env, "TINDER");

        return new BumbleOptions
        {
            Session = env.Str("BUMBLE_SESSION"),
            IsProduction = env.Raw("ENVIRONMENT") == "production",
            DryRun = env.Bool("BUMBLE_DRY_RUN"),
            Headless = env.BoolDefaultTrue("BUMBLE_HEADLESS"),
            Criteria = ProfileCriteria.FromEnv(env, "BUMBLE", tinderCriteria),
            MaxLikesPerExecution = Math.Max(0, env.Int("BUMBLE_MAX_LIKES_PER_EXECUTION", defaults.MaxLikesPerExecution)),
            MaxProfilesPerExecution = Math.Max(1, env.Int("BUMBLE_MAX_PROFILES_PER_EXECUTION", defaults.MaxProfilesPerExecution)),
            VoteDelayMs = env.Range("BUMBLE_DELAY_VOTES", "MS", defaults.VoteDelayMs),
            VoteTimeoutMs = Math.Max(2000, env.Int("BUMBLE_VOTE_TIMEOUT_MS", defaults.VoteTimeoutMs)),
        };
    }

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Session))
            errors.Add("BUMBLE_SESSION is not set. Copy the 'session' cookie from bumble.com (DevTools → Application → Cookies).");
        errors.AddRange(Criteria.Validate("BUMBLE"));
        return errors;
    }
}
