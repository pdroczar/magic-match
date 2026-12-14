using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MagicMatch.Bumble;

/// <summary>A profile as read from the card in the app.</summary>
public sealed record BumbleProfile(string Id, string? Name, int? Age, string? City, int PhotoCount, string? Bio, bool Verified)
{
    public MagicMatch.Core.ProfileFacts ToFacts() => new(Id, Name, Age, null, PhotoCount, Bio);
}

public sealed record BumbleVote(string PersonId, bool IsLike);

/// <summary>
/// Puts one card together from the frames seen while scrolling it top to bottom.
/// The card is a scrolling list whose blocks get recycled, so each block is placed at its absolute
/// position (screen position + how far the list has scrolled) to count photos without double counting.
/// Pure: frames come in, a profile comes out.
/// </summary>
public sealed partial class CardReading
{
    private const int SamePlace = 12;

    private readonly List<(string Kind, int AbsTop)> _blocks = [];
    private readonly List<string> _summary = [];
    private readonly List<string> _bio = [];
    private readonly List<string> _questions = [];
    private readonly List<string> _city = [];
    private CardSlot? _last;

    /// <summary>How far the card has scrolled since the first frame, in pixels.</summary>
    public int Offset { get; private set; }

    public int Frames { get; private set; }

    /// <summary>
    /// The bottom of the card is on screen in the last frame, vote buttons included. The buttons float in a sticky
    /// bar at the screen edge until the card is scrolled all the way, so they are checked on their own.
    /// </summary>
    public bool ReachedEnd => _last?.Section("votingContainer") is { } v &&
        v.Bounds.Bottom <= _last.List.Bottom &&
        v.Buttons.Values.All(b => b.Bottom <= _last.List.Bottom);

    public CardSlot? Last => _last;

    /// <summary>Adds the next frame. <paramref name="expectedShift"/> is used only when the frames share no visible edge.</summary>
    public void Add(CardSlot frame, int expectedShift = 0)
    {
        if (_last is not null)
            Offset += EstimateShift(_last, frame, expectedShift > 0 ? expectedShift + 200 : 1000) ?? expectedShift;

        foreach (var s in frame.Sections)
        {
            var topVisible = s.Bounds.Top > frame.List.Top || (Frames == 0 && s.Bounds.Top == frame.List.Top);
            if (topVisible)
            {
                var abs = s.Bounds.Top + Offset;
                if (!_blocks.Any(b => b.Kind == s.Kind && Math.Abs(b.AbsTop - abs) <= SamePlace))
                    _blocks.Add((s.Kind, abs));
            }
            Collect(s);
        }

        _last = frame;
        Frames++;
    }

    /// <summary>
    /// How many pixels the list moved up between two frames (0..<paramref name="maxShift"/>): every block edge
    /// inside the list in both frames votes for (before − after), and the best-backed value wins. Named blocks
    /// count double: the unnamed spacers all look alike and match each other at wrong distances. Null when nothing lines up.
    /// </summary>
    public static int? EstimateShift(CardSlot before, CardSlot after, int maxShift = 1000)
    {
        bool Inside(int y, Bounds list) => y > list.Top && y < list.Bottom;
        var votes = new Dictionary<int, int>();

        void Vote(int shift, string kind)
        {
            if (shift >= 0 && shift <= maxShift)
                votes[shift] = votes.GetValueOrDefault(shift) + (kind.Length == 0 ? 1 : 2);
        }

        foreach (var a in before.Sections)
        foreach (var b in after.Sections.Where(b => b.Kind == a.Kind))
        {
            if (Inside(a.Bounds.Top, before.List) && Inside(b.Bounds.Top, after.List))
                Vote(a.Bounds.Top - b.Bounds.Top, a.Kind);
            if (Inside(a.Bounds.Bottom, before.List) && Inside(b.Bounds.Bottom, after.List))
                Vote(a.Bounds.Bottom - b.Bounds.Bottom, a.Kind);
        }

        if (votes.Count == 0) return null;
        return votes.OrderByDescending(v => v.Value).ThenBy(v => v.Key).First().Key;
    }

    private void Collect(CardSection s)
    {
        switch (s.Kind)
        {
            case "summaryContainer":
                AddRange(_summary, s.Texts);
                return;
            case "questionRoot":
                AddRange(_questions, s.Texts.Where(t => t != "Profile card" && t != "Note"));
                return;
        }

        var bio = IndexOf(s.Texts, "My bio");
        if (bio >= 0)
            AddRange(_bio, s.Texts.Skip(bio + 1).Where(t => t != "Note"));

        var location = IndexOf(s.Texts, "My location");
        if (location >= 0 && location + 1 < s.Texts.Count)
            AddRange(_city, [s.Texts[location + 1]]);
    }

    public BumbleProfile ToProfile()
    {
        string? name = null;
        int? age = null;
        foreach (var t in _summary)
        {
            var m = NameAge().Match(t);
            if (!m.Success) continue;
            name = m.Groups[1].Value.Trim();
            age = int.Parse(m.Groups[2].Value);
            break;
        }

        var photos = _blocks.Count(b => b.Kind is "summaryContainer" or "photoContainer");
        var bio = string.Join(" / ", _bio.Concat(_questions));
        var id = Hash($"{name}|{age}|{photos}|{bio}");

        return new BumbleProfile(id, name, age, _city.FirstOrDefault(), photos, bio.Length == 0 ? null : bio,
            _summary.Contains("Photo verified"));
    }

    private static int IndexOf(IReadOnlyList<string> texts, string value)
    {
        for (var i = 0; i < texts.Count; i++)
            if (texts[i] == value) return i;
        return -1;
    }

    private static void AddRange(List<string> list, IEnumerable<string> items)
    {
        foreach (var item in items)
            if (!list.Contains(item)) list.Add(item);
    }

    private static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12].ToLowerInvariant();

    [GeneratedRegex(@"^(.*\S),\s*(\d{1,3})$")]
    private static partial Regex NameAge();
}
