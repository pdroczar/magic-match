using System.Globalization;

namespace MagicMatch.Core;

/// <summary>Typed reads over an environment-variable lookup (injectable for tests).</summary>
public sealed class Env(Func<string, string?> lookup)
{
    public static Env Process { get; } = new(Environment.GetEnvironmentVariable);

    public string? Raw(string key) => lookup(key);

    public string? Str(string key) =>
        string.IsNullOrWhiteSpace(lookup(key)) ? null : lookup(key)!.Trim();

    public int Int(string key, int fallback) =>
        int.TryParse(lookup(key), out var v) ? v : fallback;

    public double Double(string key, double fallback) =>
        double.TryParse(lookup(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    /// <summary>True only for 1/true/yes.</summary>
    public bool Bool(string key) =>
        lookup(key)?.Trim().ToLowerInvariant() is "1" or "true" or "yes";

    /// <summary>True unless explicitly 0/false/no.</summary>
    public bool BoolDefaultTrue(string key) =>
        lookup(key)?.Trim().ToLowerInvariant() is not ("0" or "false" or "no");

    public DelayRange Range(string prefix, string unit, DelayRange fallback) =>
        new DelayRange(Int($"{prefix}_MIN_{unit}", fallback.Min), Int($"{prefix}_MAX_{unit}", fallback.Max)).Normalize();

    /// <summary>A ';'-separated list, trimmed, lower-cased, de-duplicated.</summary>
    public string[] Keywords(string key) =>
        (lookup(key) ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(k => k.ToLowerInvariant())
            .Distinct()
            .ToArray();
}
