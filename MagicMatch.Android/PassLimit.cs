using System.Globalization;

namespace MagicMatch.Android;

/// <summary>
/// How long one pass may use the shared emulator (ANDROID_PASS_MINUTES), so the next app's turn starts on time.
/// </summary>
public static class PassLimit
{
    public const double DefaultMinutes = 9;

    public static TimeSpan FromEnvironment() => Parse(Environment.GetEnvironmentVariable("ANDROID_PASS_MINUTES"));

    /// <summary>Anything that is not between 1 and 60 minutes falls back to the default.</summary>
    public static TimeSpan Parse(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes) && minutes is >= 1 and <= 60
            ? TimeSpan.FromMinutes(minutes)
            : TimeSpan.FromMinutes(DefaultMinutes);
}
