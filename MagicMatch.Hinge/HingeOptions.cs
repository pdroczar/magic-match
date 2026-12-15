using MagicMatch.Core;

namespace MagicMatch.Hinge;

public sealed class HingeOptions
{
    /// <summary>adb executable (HINGE_ADB), and the device serial when more than one is attached (HINGE_DEVICE).</summary>
    public string Adb { get; init; } = "adb";
    public string? Device { get; init; }

    /// <summary>Where a screenshot is saved when a run stops on something unexpected (HINGE_SCREENSHOT_DIR).</summary>
    public string? ScreenshotDir { get; init; }

    public bool DryRun { get; init; }

    /// <summary>HINGE_* criteria; anything not set falls back to BUMBLE_*, then TINDER_*, so one set of filters drives every bot.</summary>
    public ProfileCriteria Criteria { get; init; } = new();

    /// <summary>0 = no cap (reading each card already paces the run).</summary>
    public int MaxLikesPerExecution { get; init; }
    public int MaxProfilesPerExecution { get; init; } = 30;
    public DelayRange VoteDelayMs { get; init; } = new(2000, 6000);

    public static HingeOptions FromEnvironment() => FromLookup(Environment.GetEnvironmentVariable);

    public static HingeOptions FromLookup(Func<string, string?> lookup)
    {
        var env = new Env(lookup);
        var defaults = new HingeOptions();
        var fallback = ProfileCriteria.FromEnv(env, "BUMBLE", ProfileCriteria.FromEnv(env, "TINDER"));

        return new HingeOptions
        {
            Adb = env.Str("HINGE_ADB") ?? defaults.Adb,
            Device = env.Str("HINGE_DEVICE"),
            ScreenshotDir = env.Str("HINGE_SCREENSHOT_DIR"),
            DryRun = env.Bool("HINGE_DRY_RUN"),
            Criteria = ProfileCriteria.FromEnv(env, "HINGE", fallback),
            MaxLikesPerExecution = Math.Max(0, env.Int("HINGE_MAX_LIKES_PER_EXECUTION", defaults.MaxLikesPerExecution)),
            MaxProfilesPerExecution = Math.Max(1, env.Int("HINGE_MAX_PROFILES_PER_EXECUTION", defaults.MaxProfilesPerExecution)),
            VoteDelayMs = env.Range("HINGE_DELAY_VOTES", "MS", defaults.VoteDelayMs),
        };
    }

    public IReadOnlyList<string> Validate() => Criteria.Validate("HINGE").ToList();
}
