using MagicMatch.Core;

namespace MagicMatch.Bumble;

public sealed class BumbleOptions
{
    /// <summary>adb executable (BUMBLE_ADB), and the device serial when more than one is attached (BUMBLE_DEVICE).</summary>
    public string Adb { get; init; } = "adb";
    public string? Device { get; init; }

    /// <summary>Where a screenshot is saved when a run stops on something unexpected (BUMBLE_SCREENSHOT_DIR).</summary>
    public string? ScreenshotDir { get; init; }

    public bool DryRun { get; init; }

    /// <summary>BUMBLE_* criteria; anything not set falls back to the TINDER_* value, so one set of filters drives both bots.</summary>
    public ProfileCriteria Criteria { get; init; } = new();

    /// <summary>0 = no cap (reading each card already paces the run).</summary>
    public int MaxLikesPerExecution { get; init; }
    public int MaxProfilesPerExecution { get; init; } = 20;
    public DelayRange VoteDelayMs { get; init; } = new(2000, 6000);

    public static BumbleOptions FromEnvironment() => FromLookup(Environment.GetEnvironmentVariable);

    public static BumbleOptions FromLookup(Func<string, string?> lookup)
    {
        var env = new Env(lookup);
        var defaults = new BumbleOptions();
        var tinderCriteria = ProfileCriteria.FromEnv(env, "TINDER");

        return new BumbleOptions
        {
            Adb = env.Str("BUMBLE_ADB") ?? defaults.Adb,
            Device = env.Str("BUMBLE_DEVICE"),
            ScreenshotDir = env.Str("BUMBLE_SCREENSHOT_DIR"),
            DryRun = env.Bool("BUMBLE_DRY_RUN"),
            Criteria = ProfileCriteria.FromEnv(env, "BUMBLE", tinderCriteria),
            MaxLikesPerExecution = Math.Max(0, env.Int("BUMBLE_MAX_LIKES_PER_EXECUTION", defaults.MaxLikesPerExecution)),
            MaxProfilesPerExecution = Math.Max(1, env.Int("BUMBLE_MAX_PROFILES_PER_EXECUTION", defaults.MaxProfilesPerExecution)),
            VoteDelayMs = env.Range("BUMBLE_DELAY_VOTES", "MS", defaults.VoteDelayMs),
        };
    }

    public IReadOnlyList<string> Validate() => Criteria.Validate("BUMBLE").ToList();
}
