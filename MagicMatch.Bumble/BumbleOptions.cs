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

    /// <summary>Send an opener to new matches at the start of each run (BUMBLE_SEND_MESSAGES, on unless false).</summary>
    public bool SendMessages { get; init; } = true;
    public int MaxMessagesPerExecution { get; init; } = 10;
    public DelayRange MessageDelayMs { get; init; } = new(3000, 8000);

    /// <summary>Openers, one per line (BUMBLE_OPENERS_FILE, else ANDROID_OPENERS_FILE, else ~/.config/magic-match/openers.txt).</summary>
    public string OpenersFile { get; init; } = Openers.DefaultPath;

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
            SendMessages = env.BoolDefaultTrue("BUMBLE_SEND_MESSAGES"),
            MaxMessagesPerExecution = Math.Max(0, env.Int("BUMBLE_MAX_MESSAGES_PER_EXECUTION", defaults.MaxMessagesPerExecution)),
            MessageDelayMs = env.Range("BUMBLE_DELAY_MESSAGES", "MS", defaults.MessageDelayMs),
            OpenersFile = env.Str("BUMBLE_OPENERS_FILE") ?? env.Str("ANDROID_OPENERS_FILE") ?? defaults.OpenersFile,
        };
    }

    public IReadOnlyList<string> Validate() => Criteria.Validate("BUMBLE").ToList();
}
