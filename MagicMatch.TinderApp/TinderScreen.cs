using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MagicMatch.TinderApp;

/// <summary>The card on top of the Swipe deck, as its front shows it (first photo).</summary>
/// <param name="Lines">The short lines under the name ("Lives in Miami", "3 miles away", "Passport Mode"...).</param>
/// <param name="Group">A Double Date pair or a Group Hangouts squad, not one person.</param>
public sealed record TinderCard(string? Name, int? Age, bool Verified, int? PhotoCount, IReadOnlyList<string> Lines, Bounds? OpenProfile, bool Group = false)
{
    /// <summary>What tells this card from the next one, to confirm a vote moved the deck.</summary>
    public string Fingerprint => $"{Name}|{Age}|{PhotoCount}|{string.Join(",", Lines)}";
}

/// <summary>What the Tinder app shows, parsed from a <c>uiautomator dump</c>. Pure: no device access.</summary>
/// <remarks>
/// The deck is <c>recs_cardstack</c> (the top card is the full-size one; the next card sits inset behind it) with its
/// buttons in <c>recs_gamepad</c>. "Open profile" lays the full profile (<c>user_rec_sparks_profile</c>, with its own
/// <c>user_rec_profile_gamepad</c>) over the deck, so both are in the dump at once.
/// </remarks>
public sealed partial class TinderScreen
{
    public const string Package = "com.tinder";

    private static readonly string[] DeclineTexts = ["No thanks", "No Thanks", "Not now", "Not Now", "Maybe later", "Maybe Later"];

    public string? ForegroundPackage { get; private init; }

    /// <summary>The top card of the deck, when there is one.</summary>
    public TinderCard? Card { get; private init; }

    /// <summary>The full profile is open over the deck.</summary>
    public bool Expanded { get; private init; }

    public string? ExpandedName { get; private init; }

    /// <summary>Texts of the open profile in screen order (about me, essentials, interests...), without its buttons.</summary>
    public IReadOnlyList<string> ProfileTexts { get; private init; } = [];

    /// <summary>The open profile is scrolled to its end ("Report {name}" shows).</summary>
    public bool ProfileEnd { get; private init; }

    public Bounds? CloseProfile { get; private init; }

    /// <summary>Like and Pass of whatever is in front: the open profile's buttons when it is open, else the deck's.</summary>
    public Bounds? Like { get; private init; }
    public Bounds? Pass { get; private init; }

    /// <summary>The deck's Rewind button (it undoes the last vote): nothing the bot taps may land on it.</summary>
    public Bounds? Rewind { get; private init; }

    /// <summary>A promo sheet's decline ("No thanks" under "Boost now"), when one is up. Never its main button.</summary>
    public Bounds? Decline { get; private init; }

    /// <summary>The X of the "Reply to {name}?" reminder that slides over the deck.</summary>
    public Bounds? ReminderClose { get; private init; }

    /// <summary>"It's a Match!" after a like.</summary>
    public bool MatchScreen { get; private init; }

    /// <summary>Android's own "Allow Tinder to …?" permission dialog: its "Don't allow".</summary>
    public Bounds? PermissionDeny { get; private init; }

    public Bounds? SwipeTab { get; private init; }
    public Bounds? ChatTab { get; private init; }

    /// <summary>The bottom bar shows the Swipe tab as the selected one.</summary>
    public bool OnSwipeTab { get; private init; }

    /// <summary>
    /// A lone tooltip ("In Safety Settings, discover…"): uiautomator then dumps only the tooltip's own window, a single
    /// node with its text. Tapping it closes it.
    /// </summary>
    public Bounds? Tooltip { get; private init; }

    public IReadOnlyList<string> Texts { get; private init; } = [];

    public static TinderScreen Parse(string xml)
    {
        var root = XDocument.Parse(xml).Root ?? throw new FormatException("Empty UI dump.");
        var nodes = root.Descendants("node").ToList();

        var sparks = nodes.FirstOrDefault(n => Id(n) == "user_rec_sparks_profile");
        var expandedPad = nodes.FirstOrDefault(n => Id(n) == "user_rec_profile_gamepad");
        var deckPad = nodes.FirstOrDefault(n => Id(n) == "recs_gamepad");
        var pad = sparks is not null && expandedPad is not null ? expandedPad : deckPad;

        var profileTexts = new List<string>();
        string? expandedName = null;
        var end = false;
        Bounds? closeProfile = null;
        if (sparks is not null)
        {
            expandedName = Text(sparks.Descendants("node").FirstOrDefault(n => Id(n) == "recs_card_user_headline_name"))?.TrimEnd(',', ' '); // "Ana," when the age follows
            closeProfile = BoundsOf(sparks.Descendants("node").FirstOrDefault(n =>
                Id(n) == "profile_action_button" && Attr(n, "content-desc") == "Close profile"));
            foreach (var n in sparks.Descendants("node"))
            {
                var t = Attr(n, "text").Trim();
                if (t.Length == 0 || Id(n) is "recs_card_user_headline_name" or "first_impression_reply_cta_text") continue;
                if (t.StartsWith("Report ", StringComparison.Ordinal)) { end = true; continue; }
                if (t.StartsWith("Block ", StringComparison.Ordinal) || t.StartsWith("Share ", StringComparison.Ordinal)) continue;
                profileTexts.Add(t);
            }
        }

        var permissionDeny = nodes.FirstOrDefault(n => Id(n).StartsWith("permission_deny", StringComparison.Ordinal)); // "_button", or "_and_dont_ask_again_button" the second time
        // Promos and "Reply to …?" reminders are cards in the deck too, and the card behind the top one is in the dump
        // as well (inset, hidden under it). Only the top card's buttons may be tapped.
        var top = TopOfStack(nodes);
        var topNodes = top?.DescendantsAndSelf("node").ToList() ?? [];
        var decline = topNodes.Any(n => Id(n) == "cta_primary")
            ? topNodes.FirstOrDefault(n => Id(n) == "cta_secondary" && (DeclineTexts.Contains(Attr(n, "text")) || Attr(n, "text") == "Skip"))
              ?? topNodes.FirstOrDefault(n => DeclineTexts.Contains(Attr(n, "text")))
            : null;
        // A sheet in its own window ("Hold up. Group Hangouts just dropped"): the dump then holds only the sheet, without
        // the tab bar. Its decline, or else its X.
        if (decline is null && !nodes.Any(n => Id(n) == "action_discovery"))
            decline = nodes.FirstOrDefault(n => DeclineTexts.Contains(Attr(n, "text").Trim()))
                      ?? nodes.FirstOrDefault(n => Attr(n, "content-desc") == "Close");
        var texts = nodes.Select(TextOf).Where(t => t.Length > 0).ToList();
        var withText = nodes.Where(n => TextOf(n).Length > 0).ToList();

        return new TinderScreen
        {
            ForegroundPackage = nodes.Select(n => Attr(n, "package")).FirstOrDefault(p => p.Length > 0),
            Card = top is null ? null : ReadCard(top),
            Expanded = sparks is not null,
            ExpandedName = expandedName,
            ProfileTexts = profileTexts,
            ProfileEnd = end,
            CloseProfile = closeProfile,
            Like = BoundsOf(pad?.Descendants("node").FirstOrDefault(n => Id(n) == "gamepad_like")),
            Pass = BoundsOf(pad?.Descendants("node").FirstOrDefault(n => Id(n) == "gamepad_pass")),
            Rewind = BoundsOf(deckPad?.Descendants("node").FirstOrDefault(n => Id(n) == "gamepad_rewind")),
            Decline = BoundsOf(decline),
            ReminderClose = BoundsOf(topNodes.FirstOrDefault(n => Id(n) == "message_reminder_dismiss_button")),
            MatchScreen = texts.Any(IsMatchText),
            PermissionDeny = BoundsOf(permissionDeny),
            SwipeTab = BoundsOf(nodes.FirstOrDefault(n => Id(n) == "action_discovery")),
            ChatTab = BoundsOf(nodes.FirstOrDefault(n => Id(n) == "action_matches")),
            OnSwipeTab = nodes.Any(n => Id(n) == "navigation_bar_item_large_label_view" && Attr(n, "text") == "Swipe"),
            Tooltip = nodes.Count <= 6 && withText.Count == 1 && Attr(withText[0], "package") == Package &&
                      !nodes.Any(n => Id(n) == "action_discovery")
                ? BoundsOf(withText[0])
                : null,
            Texts = texts,
        };
    }

    /// <summary>The full-size card of the stack: the next card sits inset behind it.</summary>
    private static XElement? TopOfStack(List<XElement> nodes) =>
        nodes.FirstOrDefault(n => Id(n) == "recs_cardstack")?.Elements("node")
            .Where(c => BoundsOf(c) is { } b && b.Right > b.Left)
            .OrderBy(c => BoundsOf(c)!.Value.Left + BoundsOf(c)!.Value.Top)
            .FirstOrDefault();

    /// <summary>The person on the top card, or null when the top card is not a person (a promo, a reminder).</summary>
    private static TinderCard? ReadCard(XElement top)
    {
        var inner = top.DescendantsAndSelf("node").ToList();
        if (inner.FirstOrDefault(n => Id(n) is "duos_name_row" or "squad_names") is { } group)
            return new TinderCard(TextOf(group).Trim(), null, false, null, [], null, Group: true);
        if (!inner.Any(n => Id(n) == "recs_card_user_headline_name")) return null;

        var name = Text(inner.FirstOrDefault(n => Id(n) == "recs_card_user_headline_name"));
        var ageText = Text(inner.FirstOrDefault(n => Id(n) == "recs_card_user_headline_age"));
        var photos = inner.Select(n => PhotoCountRegex().Match(Attr(n, "content-desc"))).FirstOrDefault(m => m.Success);
        var lines = inner
            .Where(n => Id(n) is "dynamic_text" or "text")
            .Select(n => Attr(n, "text").Trim())
            .Where(t => t.Length > 0)
            .ToList();

        return new TinderCard(
            name,
            int.TryParse(ageText, out var age) ? age : null,
            inner.Any(n => Id(n) == "recs_card_user_headline_verified_badge"),
            photos is null ? null : int.Parse(photos.Groups[1].Value, CultureInfo.InvariantCulture),
            lines,
            BoundsOf(inner.FirstOrDefault(n => Id(n) == "profile_action_button" && Attr(n, "content-desc") == "Open profile")));
    }

    /// <summary>"12 miles away", "1 mile away", "Less than a mile away", "8 km away" → kilometers. Null when none says.</summary>
    public static double? DistanceKm(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.StartsWith("Less than a", StringComparison.OrdinalIgnoreCase) && line.EndsWith("away", StringComparison.OrdinalIgnoreCase))
                return line.Contains("km", StringComparison.OrdinalIgnoreCase) ? 1 : 1.6;
            var m = DistanceRegex().Match(line);
            if (!m.Success) continue;
            var value = double.Parse(m.Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture);
            return m.Groups[2].Value.StartsWith("mile", StringComparison.OrdinalIgnoreCase) ? Math.Round(value * 1.609344, 1) : value;
        }
        return null;
    }

    private static bool IsMatchText(string t)
    {
        var s = t.Replace('’', '\'');
        return s.Contains("It's a Match", StringComparison.OrdinalIgnoreCase) || s.Contains("Its a Match", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@", \d+ of (\d+)$")]
    private static partial Regex PhotoCountRegex();

    [GeneratedRegex(@"^([\d,]+(?:\.\d+)?)\s*(miles?|km|kilometers?)\s+away$", RegexOptions.IgnoreCase)]
    private static partial Regex DistanceRegex();

    private static string TextOf(XElement n) =>
        Attr(n, "text") is { Length: > 0 } t ? t : Attr(n, "content-desc");

    private static string? Text(XElement? n) => n is null ? null : Attr(n, "text").Trim() is { Length: > 0 } t ? t : null;

    private static Bounds? BoundsOf(XElement? n) => n is null ? null : Bounds.Parse(Attr(n, "bounds"));

    private static string Attr(XElement n, string name) => (string?)n.Attribute(name) ?? "";

    /// <summary>Resource id without the package prefix ("com.tinder:id/foo" → "foo").</summary>
    private static string Id(XElement n)
    {
        var id = Attr(n, "resource-id");
        var slash = id.IndexOf(":id/", StringComparison.Ordinal);
        return slash >= 0 ? id[(slash + 4)..] : id;
    }
}
