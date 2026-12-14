using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MagicMatch.Bumble;

/// <summary>A screen rectangle in device pixels, as uiautomator prints it: <c>[left,top][right,bottom]</c>.</summary>
public readonly partial record struct Bounds(int Left, int Top, int Right, int Bottom)
{
    public int CenterX => (Left + Right) / 2;
    public int CenterY => (Top + Bottom) / 2;
    public int Height => Bottom - Top;

    public static Bounds Parse(string? text)
    {
        var m = BoundsRegex().Match(text ?? "");
        return m.Success
            ? new Bounds(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value))
            : default;
    }

    [GeneratedRegex(@"\[(-?\d+),(-?\d+)\]\[(-?\d+),(-?\d+)\]")]
    private static partial Regex BoundsRegex();
}

/// <summary>One block of a profile card (main photo, bio, a photo, a question, the vote buttons...).</summary>
/// <param name="Kind">Short resource id, e.g. <c>summaryContainer</c>, <c>photoContainer</c>, <c>votingContainer</c>; empty for spacers and unnamed blocks.</param>
/// <param name="Texts">Every text and content description inside, in screen order.</param>
/// <param name="Buttons">Content description → bounds, for the tappable pieces (e.g. "Like", "Not for me").</param>
public sealed record CardSection(string Kind, Bounds Bounds, IReadOnlyList<string> Texts, IReadOnlyDictionary<string, Bounds> Buttons);

/// <summary>One of the (usually two) card views in the deck. Which one is on top is not visible in the tree.</summary>
public sealed record CardSlot(int Index, Bounds List, IReadOnlyList<CardSection> Sections)
{
    public CardSection? Section(string kind) => Sections.FirstOrDefault(s => s.Kind == kind);

    /// <summary>
    /// The card is scrolled to its very top: the main photo fills the whole list. (Bounds are clipped to the
    /// list, so a scrolled main photo still "starts" at the top; its bottom gives it away.)
    /// </summary>
    public bool AtTop => Section("summaryContainer") is { } s && s.Bounds.Top <= List.Top && s.Bounds.Bottom >= List.Bottom;

    /// <summary>A comparable fingerprint of what is on screen, to tell which card moved after a scroll.</summary>
    public string Fingerprint => string.Join("|", Sections.Select(s => $"{s.Kind}@{s.Bounds.Top}-{s.Bounds.Bottom}:{string.Join(",", s.Texts)}"));
}

public sealed record ScreenDialog(string? Title, string? Message, IReadOnlyDictionary<string, Bounds> Buttons);

/// <summary>What the Bumble app shows, parsed from a <c>uiautomator dump</c>. Pure: no device access.</summary>
public sealed class BumbleScreen
{
    public const string Package = "com.bumble.app";

    /// <summary>Package of the window on screen.</summary>
    public string? ForegroundPackage { get; private init; }

    /// <summary>The People deck (swipe screen) is showing.</summary>
    public bool OnDeck { get; private init; }

    public IReadOnlyList<CardSlot> Slots { get; private init; } = [];
    public ScreenDialog? Dialog { get; private init; }
    public IReadOnlyList<string> Texts { get; private init; } = [];

    /// <summary>The "People" tab in the bottom bar, when visible.</summary>
    public Bounds? PeopleTab { get; private init; }

    /// <summary>An "X" close button (content description "Close"), as on full-screen feature intros, when there is one.</summary>
    public Bounds? CloseButton { get; private init; }

    public static BumbleScreen Parse(string xml)
    {
        var root = XDocument.Parse(xml).Root ?? throw new FormatException("Empty UI dump.");
        var nodes = root.Descendants("node").ToList();

        var stack = nodes.FirstOrDefault(n => Id(n) == "encountersStackContainer");
        var slots = new List<CardSlot>();
        if (stack is not null)
        {
            var index = 0;
            foreach (var slot in stack.Elements("node"))
            {
                var list = slot.Descendants("node").FirstOrDefault(n => Id(n) == "encountersGridProfile_list");
                if (list is null) continue;
                slots.Add(new CardSlot(index++, Bounds.Parse(Attr(list, "bounds")), list.Elements("node").Select(ToSection).ToList()));
            }
        }

        ScreenDialog? dialog = null;
        var title = nodes.FirstOrDefault(n => Id(n) == "alertTitle");
        var message = nodes.FirstOrDefault(n => Attr(n, "resource-id") == "android:id/message");
        if (title is not null || message is not null)
        {
            var buttons = nodes
                .Where(n => Attr(n, "resource-id") is "android:id/button1" or "android:id/button2" or "android:id/button3")
                .Where(n => Attr(n, "text").Length > 0)
                .GroupBy(n => Attr(n, "text"))
                .ToDictionary(g => g.Key, g => Bounds.Parse(Attr(g.First(), "bounds")));
            dialog = new ScreenDialog(title is null ? null : Attr(title, "text"), message is null ? null : Attr(message, "text"), buttons);
        }

        var tabBar = nodes.FirstOrDefault(n => Id(n) == "mainApp_navigationTabBar");
        var people = tabBar?.Descendants("node").FirstOrDefault(n => Attr(n, "content-desc") == "People");
        var close = nodes.FirstOrDefault(n => Attr(n, "content-desc") == "Close");

        return new BumbleScreen
        {
            ForegroundPackage = nodes.Select(n => Attr(n, "package")).FirstOrDefault(p => p.Length > 0),
            OnDeck = nodes.Any(n => Id(n) == "encounters_root"),
            Slots = slots,
            Dialog = dialog,
            Texts = nodes.Select(TextOf).Where(t => t.Length > 0).ToList(),
            PeopleTab = people is null ? null : Bounds.Parse(Attr(people, "bounds")),
            CloseButton = close is null ? null : Bounds.Parse(Attr(close, "bounds")),
        };
    }

    private static CardSection ToSection(XElement item)
    {
        var inner = item.DescendantsAndSelf("node").ToList();
        var buttons = new Dictionary<string, Bounds>();
        foreach (var n in inner)
        {
            var desc = Attr(n, "content-desc");
            if (desc.Length > 0) buttons.TryAdd(desc, Bounds.Parse(Attr(n, "bounds")));
        }

        return new CardSection(
            ShortKind(Id(item)),
            Bounds.Parse(Attr(item, "bounds")),
            inner.Select(TextOf).Where(t => t.Length > 0).ToList(),
            buttons);
    }

    private static string ShortKind(string id) =>
        id.Replace("encountersGridItem_", "").Replace("encountersGridProfile_", "");

    private static string TextOf(XElement n) =>
        Attr(n, "text") is { Length: > 0 } t ? t : Attr(n, "content-desc");

    private static string Attr(XElement n, string name) => (string?)n.Attribute(name) ?? "";

    /// <summary>Resource id without the package prefix ("com.bumble.app:id/foo" → "foo").</summary>
    private static string Id(XElement n)
    {
        var id = Attr(n, "resource-id");
        var slash = id.IndexOf(":id/", StringComparison.Ordinal);
        return slash >= 0 ? id[(slash + 4)..] : id;
    }
}
