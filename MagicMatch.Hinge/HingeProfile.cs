using System.Security.Cryptography;
using System.Text;
using MagicMatch.Core;

namespace MagicMatch.Hinge;

/// <summary>A profile as read from the Discover card in the app.</summary>
public sealed record HingeProfile(
    string Id, string? Name, int? Age, string? Gender, string? Place, IReadOnlyList<string> Prompts, bool Verified)
{
    /// <summary>Hinge makes every profile show six photos, so they are not counted.</summary>
    public const int PhotoCount = 6;

    /// <summary>The prompts and the gender are the "bio" the keyword filter checks.</summary>
    public ProfileFacts ToFacts() =>
        new(Id, Name, Age, null, PhotoCount, string.Join("\n", Prompts.Prepend(Gender ?? "")).Trim());
}

public sealed record HingeVote(string PersonId, bool IsLike);

/// <summary>Puts one card together from the frames seen while scrolling it top to bottom. Pure.</summary>
public sealed class HingeCardReading
{
    private readonly List<string> _prompts = [];
    private readonly Dictionary<string, string> _vitals = [];
    private string? _name;
    private bool _verified;

    public int Frames { get; private set; }

    public void Add(HingeScreen frame)
    {
        if (Frames > 0 && frame.Name != _name)
            throw new HingeStopException($"The card changed while it was being read ({LogMask.Name(_name)} → {LogMask.Name(frame.Name)}).");
        _name = frame.Name;
        _verified |= frame.Verified;
        foreach (var p in frame.Prompts.Where(p => !_prompts.Contains(p))) _prompts.Add(p);
        foreach (var (k, v) in frame.Vitals) _vitals.TryAdd(k, v);
        Frames++;
    }

    public HingeProfile ToProfile()
    {
        var age = _vitals.TryGetValue("Age", out var a) && int.TryParse(a, out var n) ? n : (int?)null;
        var place = _vitals.GetValueOrDefault("Location") ?? _vitals.GetValueOrDefault("Hometown");
        return new HingeProfile(IdOf(_name, _prompts), _name, age, _vitals.GetValueOrDefault("Gender"), place, _prompts.ToList(), _verified);
    }

    /// <summary>A stable id for logs and vote checks: the app shows no ids, so it is a hash of what the card says.</summary>
    public static string IdOf(string? name, IEnumerable<string> prompts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name + "\n" + string.Join("\n", prompts))))[..12].ToLowerInvariant();
}
