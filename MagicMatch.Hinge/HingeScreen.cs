using System.Xml.Linq;

namespace MagicMatch.Hinge;

/// <summary>What the Hinge app shows, parsed from a <c>uiautomator dump</c>. Pure: no device access.</summary>
/// <remarks>
/// Hinge is Jetpack Compose: no resource ids, but every control has a spoken label ("Skip Ana", "Like photo",
/// "Prompt: … Answer: …"), and those labels are what this reads.
/// </remarks>
public sealed class HingeScreen
{
    public const string Package = "co.hinge.app";

    /// <summary>Package of the window on screen.</summary>
    public string? ForegroundPackage { get; private init; }

    /// <summary>The person on the Discover card, from the card's own "Skip {name}" button.</summary>
    public string? Name { get; private init; }

    /// <summary>The "Skip {name}" button: there is a card to vote on.</summary>
    public Bounds? Skip { get; private init; }

    /// <summary>The card's big name header shows only while the card is at its top (scrolled, the name moves to a bar without a text node).</summary>
    public bool AtTop { get; private init; }

    /// <summary>The scrolling card (full width), when there is one.</summary>
    public Bounds? Card { get; private init; }

    /// <summary>The heart buttons on the card's photos, videos and prompts ("Like photo", "Like prompt", "Like video prompt"...).</summary>
    public IReadOnlyList<Bounds> LikeButtons { get; private init; } = [];

    /// <summary>Prompt and answer texts on screen ("Prompt: My simple pleasures. Answer: …").</summary>
    public IReadOnlyList<string> Prompts { get; private init; } = [];

    /// <summary>Profile facts on screen, label → value ("Age" → "26", "Hometown" → "Miami").</summary>
    public IReadOnlyDictionary<string, string> Vitals { get; private init; } = new Dictionary<string, string>();

    public bool Verified { get; private init; }

    /// <summary>The like sheet's send button ("Send like" or, with HingeX, "Send priority like"). Never the Rose button.</summary>
    public Bounds? SendLike { get; private init; }

    /// <summary>"Send a Rose instead?" upsell after a like: its "Send Like anyway" button.</summary>
    public Bounds? SendLikeAnyway { get; private init; }

    /// <summary>
    /// "Too many people are waiting for your reply ... Reply or end the conversation with these matches, then you can
    /// send likes": Hinge refused the like, and will refuse every like until enough chats are answered or ended.
    /// </summary>
    public bool RepliesDue { get; private init; }

    /// <summary>"Something went wrong … Try again": Hinge's own error screen, with its retry button.</summary>
    public Bounds? TryAgain { get; private init; }

    /// <summary>The Discover tab in the bottom bar, when visible.</summary>
    public Bounds? DiscoverTab { get; private init; }

    /// <summary>An "X" close button (content description "Close"), when there is one.</summary>
    public Bounds? CloseButton { get; private init; }

    /// <summary>Only an invisible full-screen "Close sheet" layer is left (a sheet closed under it): the app needs a restart.</summary>
    public bool StuckSheet { get; private init; }

    /// <summary>A polite decline on a promo sheet ("No thanks", "Not now", "Maybe later"), when there is one.</summary>
    public Bounds? Decline { get; private init; }

    /// <summary>The "OK" of a one-button tip dialog ("See someone you're into? Send a like to help us learn your type.").</summary>
    public Bounds? TipOk { get; private init; }

    public IReadOnlyList<string> Texts { get; private init; } = [];

    /// <summary>Everything on screen with its place: it changes whenever the card scrolls.</summary>
    public string Fingerprint { get; private init; } = "";

    public bool OnDeck => Skip is not null;

    public static HingeScreen Parse(string xml)
    {
        var root = XDocument.Parse(xml).Root ?? throw new FormatException("Empty UI dump.");
        var nodes = root.Descendants("node").ToList();

        var skip = nodes.FirstOrDefault(n => Desc(n).StartsWith("Skip ", StringComparison.Ordinal) && Desc(n) != "Skip");
        var card = nodes.FirstOrDefault(n => Attr(n, "scrollable") == "true" && Attr(n, "class") == "android.view.View" &&
                                             Bounds.Parse(Attr(n, "bounds")) is { Left: 0 } b && b.Right >= 1000);

        var vitals = new Dictionary<string, string>();
        foreach (var label in nodes)
        {
            // A fact is a labelled icon followed by its value: <View desc="Age"/><TextView text="26"/>, alone in their row.
            if (Desc(label).Length == 0 || Attr(label, "text").Length > 0 || label.Parent?.Elements("node").Count() != 2) continue;
            if (label.ElementsAfterSelf("node").FirstOrDefault() is { } value && Attr(value, "text").Length > 0 && Desc(value).Length == 0)
                vitals.TryAdd(Desc(label), Attr(value, "text"));
        }

        Bounds? Find(Func<XElement, bool> match) => nodes.FirstOrDefault(match) is { } n ? Bounds.Parse(Attr(n, "bounds")) : null;

        return new HingeScreen
        {
            ForegroundPackage = nodes.Select(n => Attr(n, "package")).FirstOrDefault(p => p.Length > 0),
            Name = skip is null ? null : Desc(skip)["Skip ".Length..].Trim(),
            Skip = skip is null ? null : Bounds.Parse(Attr(skip, "bounds")),
            AtTop = skip is not null && nodes.Any(n => Attr(n, "text").Trim() == Desc(skip)["Skip ".Length..].Trim()),
            Card = card is null ? null : Bounds.Parse(Attr(card, "bounds")),
            LikeButtons = nodes.Where(n => Attr(n, "class") == "android.widget.Button" && Desc(n).StartsWith("Like ", StringComparison.Ordinal)).Select(n => Bounds.Parse(Attr(n, "bounds"))).ToList(),
            Prompts = nodes.Select(Desc).Where(d => d.StartsWith("Prompt: ", StringComparison.Ordinal)).ToList(),
            Vitals = vitals,
            Verified = nodes.Any(n => Desc(n) == "Selfie Verified"),
            SendLike = Find(n => Desc(n).Equals("Send like", StringComparison.OrdinalIgnoreCase) ||
                                 Desc(n).Equals("Send priority like", StringComparison.OrdinalIgnoreCase)),
            SendLikeAnyway = Find(n => Attr(n, "text").Equals("Send Like anyway", StringComparison.OrdinalIgnoreCase)),
            RepliesDue = skip is null && nodes.Select(TextOf).Any(t =>
                t.Contains("waiting for your reply", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("waiting for your response", StringComparison.OrdinalIgnoreCase)),
            TryAgain = nodes.Any(n => Attr(n, "text").Contains("gone wrong", StringComparison.OrdinalIgnoreCase) ||
                                      Attr(n, "text").Equals("Something went wrong", StringComparison.OrdinalIgnoreCase))
                ? Find(n => Attr(n, "text").Equals("Try again", StringComparison.OrdinalIgnoreCase))
                : null,
            DiscoverTab = Find(n => Desc(n) == "Discover"),
            CloseButton = Find(n => Desc(n) == "Close"),
            TipOk = TipOkOf(nodes),
            StuckSheet = nodes.Select(TextOf).Where(t => t.Length > 0).ToList() is ["Close sheet"],
            Decline = nodes.Any(n => Desc(n).StartsWith("Skip ", StringComparison.Ordinal))
                ? null
                : Find(n => Attr(n, "text").Trim() is "No thanks" or "No, thanks" or "Not now" or "Maybe later"),
            Texts = nodes.Select(TextOf).Where(t => t.Length > 0).ToList(),
            Fingerprint = string.Join("|", nodes.Where(n => TextOf(n).Length > 0).Select(n => $"{TextOf(n)}@{Attr(n, "bounds")}")),
        };
    }

    private static readonly string[] Upsell = ["Rose", "Boost", "Upgrade", "Subscribe", "HingeX", "Buy", "Purchase", "$"];

    /// <summary>
    /// The "OK" (or "Got it") of an informational notice: Hinge's dialog with a single primary button, or a Compose
    /// notice ("Control which matches you hear from ... OK"). Never on anything with a second button or that sells something.
    /// </summary>
    private static Bounds? TipOkOf(List<XElement> nodes)
    {
        if (nodes.Any(n => Attr(n, "resource-id").EndsWith(":id/dialog_secondary_button", StringComparison.Ordinal)))
            return null;
        if (nodes.Any(n => Desc(n).StartsWith("Skip ", StringComparison.Ordinal)))
            return null; // a card is on screen: nothing to acknowledge
        if (nodes.Select(TextOf).Any(t => Upsell.Any(u => t.Contains(u, StringComparison.OrdinalIgnoreCase))))
            return null;
        var ok = nodes.FirstOrDefault(n => Attr(n, "text").Trim() is var t &&
                                           (t.Equals("OK", StringComparison.OrdinalIgnoreCase) || t.Equals("Got it", StringComparison.OrdinalIgnoreCase)));
        return ok is null ? null : Bounds.Parse(Attr(ok, "bounds"));
    }

    private static string TextOf(XElement n) => Attr(n, "text") is { Length: > 0 } t ? t : Desc(n);
    private static string Desc(XElement n) => Attr(n, "content-desc");
    private static string Attr(XElement n, string name) => (string?)n.Attribute(name) ?? "";
}
