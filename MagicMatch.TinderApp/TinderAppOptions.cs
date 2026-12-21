using MagicMatch.Core;

namespace MagicMatch.TinderApp;

/// <summary>
/// Settings for the Tinder Android app on the local emulator, read from TINDER_* (the file is
/// ~/.config/magic-match/tinder.env). These are local only: the GitHub Actions bot keeps its own variables.
/// </summary>
public sealed class TinderAppOptions
{
    /// <summary>adb executable (TINDER_ADB), and the device serial when more than one is attached (TINDER_DEVICE).</summary>
    public string Adb { get; init; } = "adb";
    public string? Device { get; init; }

    /// <summary>Where a screenshot is saved when a run stops on something unexpected (TINDER_SCREENSHOT_DIR).</summary>
    public string? ScreenshotDir { get; init; }

    public bool DryRun { get; init; }

    /// <summary>TINDER_* criteria; anything not set falls back to BUMBLE_*, so one set of filters can drive every bot.</summary>
    public ProfileCriteria Criteria { get; init; } = new();

    /// <summary>0 = no cap (Platinum has unlimited likes; reading each profile already paces the run).</summary>
    public int MaxLikesPerExecution { get; init; }
    public int MaxProfilesPerExecution { get; init; } = 40;
    public DelayRange VoteDelayMs { get; init; } = new(1500, 4000);

    /// <summary>Send an opener to new matches at the start of each run (TINDER_SEND_MESSAGES, on unless false).</summary>
    public bool SendMessages { get; init; } = true;
    public int MaxMessagesPerExecution { get; init; } = 10;
    public DelayRange MessageDelayMs { get; init; } = new(3000, 8000);

    /// <summary>Openers, one per line (TINDER_OPENERS_FILE, else ANDROID_OPENERS_FILE, else ~/.config/magic-match/openers.txt).</summary>
    public string OpenersFile { get; init; } = Openers.DefaultPath;

    public static TinderAppOptions FromEnvironment() => FromLookup(Environment.GetEnvironmentVariable);

    public static TinderAppOptions FromLookup(Func<string, string?> lookup)
    {
        var env = new Env(lookup);
        var defaults = new TinderAppOptions();

        return new TinderAppOptions
        {
            Adb = env.Str("TINDER_ADB") ?? defaults.Adb,
            Device = env.Str("TINDER_DEVICE"),
            ScreenshotDir = env.Str("TINDER_SCREENSHOT_DIR"),
            DryRun = env.Bool("TINDER_DRY_RUN"),
            Criteria = ProfileCriteria.FromEnv(env, "TINDER", ProfileCriteria.FromEnv(env, "BUMBLE")),
            MaxLikesPerExecution = Math.Max(0, env.Int("TINDER_MAX_LIKES_PER_EXECUTION", defaults.MaxLikesPerExecution)),
            MaxProfilesPerExecution = Math.Max(1, env.Int("TINDER_MAX_PROFILES_PER_EXECUTION", defaults.MaxProfilesPerExecution)),
            VoteDelayMs = env.Range("TINDER_DELAY_VOTES", "MS", defaults.VoteDelayMs),
            SendMessages = env.BoolDefaultTrue("TINDER_SEND_MESSAGES"),
            MaxMessagesPerExecution = Math.Max(0, env.Int("TINDER_MAX_MESSAGES_PER_EXECUTION", defaults.MaxMessagesPerExecution)),
            MessageDelayMs = env.Range("TINDER_DELAY_MESSAGES", "MS", defaults.MessageDelayMs),
            OpenersFile = env.Str("TINDER_OPENERS_FILE") ?? env.Str("ANDROID_OPENERS_FILE") ?? defaults.OpenersFile,
        };
    }

    public IReadOnlyList<string> Validate() => Criteria.Validate("TINDER").ToList();
}
