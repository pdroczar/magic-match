using System.Security;
using MagicMatch.Bumble;
using Microsoft.Extensions.Logging.Abstractions;

namespace MagicMatch.Tests;

public class BumbleTests
{
    // ---- uiautomator dumps (synthetic, shaped like the Bumble app's) ----

    private const int ListTop = 304, ListBottom = 2162;

    /// <summary>A section: resource id (short), top, bottom, then texts; "desc:" marks a content description.</summary>
    private sealed record S(string Kind, int Top, int Bottom, params string[] Texts);

    private static string Node(string? id, int top, int bottom, string inner = "", string text = "", string desc = "") =>
        $"""<node index="0" text="{SecurityElement.Escape(text)}" resource-id="{(id is null ? "" : "com.bumble.app:id/" + id)}" class="android.view.View" package="com.bumble.app" content-desc="{SecurityElement.Escape(desc)}" bounds="[21,{top}][1059,{bottom}]">{inner}</node>""";

    private static string Section(S s)
    {
        var inner = string.Concat(s.Texts.Select((t, i) => t.StartsWith("desc:")
            ? Node(null, s.Top + i, s.Top + i + 1, desc: t[5..])
            : Node(null, s.Top + i, s.Top + i + 1, text: t)));
        return Node(s.Kind.Length == 0 ? null : "encountersGridItem_" + s.Kind, s.Top, s.Bottom, inner);
    }

    private static string Slot(params S[] sections) =>
        Node(null, 283, 2183, Node("profile_root_container", ListTop, ListBottom,
            Node("encountersGridProfile_list", ListTop, ListBottom, string.Concat(sections.Select(Section)))));

    private static string Dump(string body, string extra = "") =>
        $"""<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation="0">{Node("encounters_root", 283, 2183, Node("encountersStackContainer", 283, 2183, body))}{extra}</hierarchy>""";

    private static CardSlot Frame(params S[] sections) => BumbleScreen.Parse(Dump(Slot(sections))).Slots[0];

    [Fact]
    public void Parses_the_deck_slots_sections_and_buttons()
    {
        var screen = BumbleScreen.Parse(Dump(
            Slot(new S("summaryContainer", ListTop, ListBottom, "desc:Ana’s main photo", "desc:Photo verified", "Ana, 29")) +
            Slot(new S("votingContainer", 1179, 1678, "desc:Not for me", "desc:Like"))));

        Assert.True(screen.OnDeck);
        Assert.Equal(BumbleScreen.Package, screen.ForegroundPackage);
        Assert.Equal(2, screen.Slots.Count);
        Assert.True(screen.Slots[0].AtTop);
        Assert.False(Frame(new S("summaryContainer", ListTop, 1675), new S("aboutContainer", 1717, 2067)).AtTop);
        Assert.Equal(["Ana’s main photo", "Photo verified", "Ana, 29"], screen.Slots[0].Sections[0].Texts);
        Assert.Equal(1179 + 1, screen.Slots[1].Section("votingContainer")!.Buttons["Like"].Top);
        Assert.Null(screen.Dialog);
    }

    [Fact]
    public void Parses_a_dialog()
    {
        var dialog = """
            <node index="0" text="Not interested?" resource-id="com.bumble.app:id/alertTitle" class="android.widget.TextView" package="com.bumble.app" content-desc="" bounds="[133,1069][947,1140]" />
            <node index="1" text="Swiping a profile to the left means that you aren't interested." resource-id="android:id/message" class="android.widget.TextView" package="com.bumble.app" content-desc="" bounds="[70,1161][1010,1267]" />
            <node index="2" text="CANCEL" resource-id="android:id/button2" class="android.widget.Button" package="com.bumble.app" content-desc="" bounds="[418,1298][620,1440]" />
            <node index="3" text="NOT INTERESTED" resource-id="android:id/button1" class="android.widget.Button" package="com.bumble.app" content-desc="" bounds="[620,1298][978,1440]" />
            """;
        var screen = BumbleScreen.Parse(Dump("", dialog));

        Assert.Equal("Not interested?", screen.Dialog!.Title);
        Assert.Equal(new Bounds(620, 1298, 978, 1440), screen.Dialog.Buttons["NOT INTERESTED"]);
        Assert.Empty(screen.Slots);
    }

    [Fact]
    public void Estimates_the_scroll_from_edges_seen_in_both_frames()
    {
        var before = Frame(new S("photoContainer", 304, 978), new S("", 978, 1020), new S("questionRoot", 1020, 1488), new S("", 1488, 1530), new S("photoContainer", 1530, 2162));
        var after = Frame(new S("questionRoot", 441, 909), new S("", 909, 951), new S("photoContainer", 951, 2162));

        Assert.Equal(579, CardReading.EstimateShift(before, after));
        Assert.Null(CardReading.EstimateShift(Frame(new S("photoContainer", 304, 2162)), Frame(new S("photoContainer", 304, 2162))));
    }

    [Fact]
    public void Reads_a_card_across_frames_counting_each_photo_once()
    {
        // Content (absolute): summary 0-1858, spacer, bio 1900-2250, photo A 2292-3592, question 3634-4100, photo B 4142-5442, voting 5484-5983.
        var reading = new CardReading();
        int Y(int abs, int offset) => ListTop + abs - offset;
        S At(string kind, int absTop, int absBottom, int offset, params string[] texts) =>
            new(kind, Math.Max(ListTop, Y(absTop, offset)), Math.Min(ListBottom, Y(absBottom, offset)), texts);

        var card = new (string Kind, int Top, int Bottom, string[] Texts)[]
        {
            ("summaryContainer", 0, 1858, ["desc:Ana’s main photo", "desc:Photo verified", "Ana, 29"]),
            ("", 1858, 1900, []),
            ("aboutContainer", 1900, 2250, ["desc:Profile card", "My bio", "Beach and books", "Note"]),
            ("", 2250, 2292, []),
            ("photoContainer", 2292, 3592, ["desc:Profile card", "Note"]),
            ("", 3592, 3634, []),
            ("questionRoot", 3634, 4100, ["desc:Profile card", "My ideal Sunday", "Brunch then the beach", "Note"]),
            ("", 4100, 4142, []),
            ("photoContainer", 4142, 5442, ["desc:Profile card", "Note"]),
            ("", 5442, 5484, []),
            ("aboutContainer", 5484, 5700, ["desc:Profile card", "My location", "Miami"]),
            ("", 5700, 5742, []),
            ("votingContainer", 5742, 6241, ["desc:Not for me", "desc:Like"]),
        };

        for (var offset = 0; ; offset = Math.Min(offset + 579, 6241 - 1858))
        {
            var frame = Frame(card
                .Where(c => Y(c.Bottom, offset) > ListTop && Y(c.Top, offset) < ListBottom)
                .Select(c => At(c.Kind, c.Top, c.Bottom, offset, c.Texts)).ToArray());
            reading.Add(frame, 579);
            Assert.Equal(offset, reading.Offset);
            if (reading.ReachedEnd) break;
        }

        var p = reading.ToProfile();
        Assert.Equal("Ana", p.Name);
        Assert.Equal(29, p.Age);
        Assert.Equal(3, p.PhotoCount);
        Assert.Equal("Miami", p.City);
        Assert.True(p.Verified);
        Assert.Equal("Beach and books / My ideal Sunday / Brunch then the beach", p.Bio);
        Assert.Equal(12, p.Id.Length);
    }

    [Fact]
    public void Bumble_criteria_fall_back_to_tinder_values()
    {
        var env = new Dictionary<string, string?>
        {
            ["TINDER_MIN_AGE"] = "18",
            ["TINDER_MAX_AGE"] = "60",
            ["TINDER_BIO_EXCLUDE_KEYWORDS"] = "onlyfans",
            ["BUMBLE_MAX_AGE"] = "40",
        };
        var options = BumbleOptions.FromLookup(k => env.GetValueOrDefault(k));

        Assert.Equal(18, options.Criteria.MinAge);
        Assert.Equal(40, options.Criteria.MaxAge);
        Assert.Equal(["onlyfans"], options.Criteria.BioExcludeKeywords);
        Assert.Equal(0, options.MaxLikesPerExecution);
        Assert.Empty(options.Validate());
    }

    // ---- Bot behavior against a fake page ----

    private sealed class FakePage(params BumbleProfile[] deck) : IBumblePage
    {
        private readonly List<BumbleProfile> _deck = deck.ToList();
        public List<bool> Votes { get; } = [];
        public Func<bool, BumbleProfile, BumbleVote?> Respond { get; set; } = (like, p) => new BumbleVote(p.Id, like);

        public Task<BumbleProfile?> CurrentAsync(CancellationToken ct) =>
            Task.FromResult(_deck.FirstOrDefault());

        public Task<BumbleVote?> VoteAsync(bool like, CancellationToken ct)
        {
            Votes.Add(like);
            var vote = Respond(like, _deck[0]);
            if (vote is not null) _deck.RemoveAt(0);
            return Task.FromResult(vote);
        }
    }

    private static BumbleProfile P(string id, int age = 28, int photos = 4) =>
        new(id, "Name" + id, age, "Miami", photos, "hi", true);

    private static BumbleBot Bot(IBumblePage page, Action<Dictionary<string, string?>>? configure = null)
    {
        var env = new Dictionary<string, string?>
        {
            ["BUMBLE_MIN_AGE"] = "20",
            ["BUMBLE_MAX_AGE"] = "40",
            ["BUMBLE_MIN_PHOTOS"] = "2",
        };
        configure?.Invoke(env);
        var options = BumbleOptions.FromLookup(k => env.GetValueOrDefault(k));
        return new BumbleBot(options, page, NullLogger.Instance, (_, _) => Task.CompletedTask);
    }

    [Fact]
    public async Task Likes_and_passes_through_the_page_until_the_deck_ends()
    {
        var page = new FakePage(P("1"), P("2", age: 55), P("3"));

        var summary = await Bot(page).RunAsync();

        Assert.Equal([true, false, true], page.Votes);
        Assert.Equal(2, summary.Likes);
        Assert.Equal(1, summary.Passes);
    }

    [Fact]
    public async Task Stops_at_the_like_cap_when_one_is_set()
    {
        var page = new FakePage(P("1"), P("2"), P("3"));

        var summary = await Bot(page, e => e["BUMBLE_MAX_LIKES_PER_EXECUTION"] = "2").RunAsync();

        Assert.Equal(2, summary.Likes);
        Assert.Equal(2, page.Votes.Count);
    }

    [Fact]
    public async Task Stops_when_the_page_does_not_confirm_a_vote()
    {
        var page = new FakePage(P("1"), P("2")) { Respond = (_, _) => null };

        await Assert.ThrowsAsync<BumbleStopException>(() => Bot(page).RunAsync());
        Assert.Single(page.Votes);
    }

    [Fact]
    public async Task Stops_when_the_page_voted_on_a_different_profile()
    {
        var page = new FakePage(P("1"), P("2")) { Respond = (like, _) => new BumbleVote("someone-else", like) };

        var ex = await Assert.ThrowsAsync<BumbleStopException>(() => Bot(page).RunAsync());
        Assert.Contains("different profile", ex.Message);
    }

    [Fact]
    public async Task Dry_run_reads_the_top_card_without_voting()
    {
        var page = new FakePage(P("1", photos: 1), P("2"));

        var summary = await Bot(page, e => e["BUMBLE_DRY_RUN"] = "true").RunAsync();

        Assert.Empty(page.Votes);
        Assert.Equal(1, summary.Seen);
        Assert.Equal(1, summary.Passes);
    }

    // ---- The Android page against a fake device ----

    private sealed class FakeDevice(Func<FakeDevice, string> screen) : IDevice
    {
        public List<string> Shell { get; } = [];
        public int Restarts => Shell.Count(c => c.Contains("force-stop"));
        public int Drags { get; private set; }
        public List<(int X, int Y)> Taps { get; } = [];
        public int Backs { get; private set; }

        public Task<string> DumpAsync(CancellationToken ct) => Task.FromResult(screen(this));
        public Task TapAsync(int x, int y, CancellationToken ct) { Taps.Add((x, y)); return Task.CompletedTask; }
        public Task DragAsync(int x1, int y1, int x2, int y2, CancellationToken ct) { Drags++; return Task.CompletedTask; }
        public Task BackAsync(CancellationToken ct) { Backs++; return Task.CompletedTask; }
        public Task<string> ShellAsync(string command, CancellationToken ct) { Shell.Add(command); return Task.FromResult(""); }
        public Task ScreenshotAsync(string path, CancellationToken ct) => Task.CompletedTask;
    }

    private static readonly string EmptyDeck = Dump("");

    private static readonly string CardAtTop = Dump(Slot(
        new S("summaryContainer", ListTop, ListBottom, "desc:Ana’s main photo", "Ana, 29")));

    private static readonly string CardScrolledToEnd = Dump(Slot(
        new S("summaryContainer", ListTop, 1500, "desc:Ana’s main photo", "Ana, 29"),
        new S("aboutContainer", 1542, 1700, "My location", "Miami"),
        new S("votingContainer", 1742, 2100, "desc:Not for me", "desc:Like")));

    private static AndroidBumblePage Page(IDevice device) =>
        new(BumbleOptions.FromLookup(_ => null), device, NullLogger.Instance, (_, _) => Task.CompletedTask);

    [Fact]
    public async Task Restarts_the_app_when_the_deck_hangs_empty_and_reads_the_card_after()
    {
        var device = new FakeDevice(d => d.Restarts == 0 ? EmptyDeck : d.Drags == 0 ? CardAtTop : CardScrolledToEnd);

        var profile = await Page(device).CurrentAsync(CancellationToken.None);

        Assert.Equal(1, device.Restarts);
        Assert.Equal("Ana", profile!.Name);
        Assert.Equal("Miami", profile.City);
    }

    [Fact]
    public async Task Restarts_a_few_times_at_most_when_the_deck_is_really_empty()
    {
        var device = new FakeDevice(_ => EmptyDeck);
        var page = Page(device);

        Assert.Null(await page.CurrentAsync(CancellationToken.None));
        Assert.Null(await page.CurrentAsync(CancellationToken.None));
        Assert.Equal(3, device.Restarts);
    }

    private static readonly string ReactionsIntro = $"""
        <?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation="0">
        <node index="0" text="" resource-id="android:id/content" class="android.widget.FrameLayout" package="com.bumble.app" content-desc="" bounds="[0,136][1080,2337]">
        <node index="0" text="LIKE THEM? SAY IT WITH A REACTION" resource-id="" class="android.widget.TextView" package="com.bumble.app" content-desc="" bounds="[53,1279][1027,1462]" />
        <node index="1" text="" resource-id="" class="android.view.View" package="com.bumble.app" content-desc="Get started" bounds="[53,2148][1027,2274]" />
        <node index="2" text="" resource-id="" class="android.view.View" package="com.bumble.app" content-desc="Close" bounds="[938,163][1033,258]" />
        </node></hierarchy>
        """;

    [Fact]
    public async Task Closes_a_feature_intro_with_its_X_and_never_taps_get_started()
    {
        var device = new FakeDevice(d => d.Taps.Count == 0 ? ReactionsIntro : d.Drags == 0 ? CardAtTop : CardScrolledToEnd);
        var page = Page(device);

        await page.OpenAsync(CancellationToken.None);
        var profile = await page.CurrentAsync(CancellationToken.None);

        Assert.Equal([(985, 210)], device.Taps);
        Assert.Equal("Ana", profile!.Name);
    }

    private static readonly string FeedbackSheet = $"""
        <?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation="0">
        <node index="0" text="" resource-id="android:id/content" class="android.widget.FrameLayout" package="com.bumble.app" content-desc="" bounds="[0,136][1080,2337]">
        <node index="0" text="" resource-id="" class="android.view.View" package="com.bumble.app" content-desc="Close" bounds="[0,1454][63,1580]" />
        <node index="1" text="Enjoying Bumble?" resource-id="" class="android.widget.TextView" package="com.bumble.app" content-desc="" bounds="[319,1743][761,1819]" />
        <node index="2" text="Yes" resource-id="" class="android.widget.TextView" package="com.bumble.app" content-desc="" bounds="[507,2017][574,2070]" />
        <node index="3" text="No" resource-id="" class="android.widget.TextView" package="com.bumble.app" content-desc="" bounds="[513,2164][567,2217]" />
        </node></hierarchy>
        """;

    [Fact]
    public async Task Answers_no_to_the_enjoying_bumble_sheet()
    {
        var device = new FakeDevice(d => d.Taps.Count == 0 ? FeedbackSheet : d.Drags == 0 ? CardAtTop : CardScrolledToEnd);
        var page = Page(device);

        await page.OpenAsync(CancellationToken.None);
        var profile = await page.CurrentAsync(CancellationToken.None);

        Assert.Equal([(540, 2190)], device.Taps);
        Assert.Equal("Ana", profile!.Name);
    }

    [Fact]
    public async Task Does_not_restart_when_cards_are_on_screen()
    {
        var device = new FakeDevice(d => d.Drags == 0 ? CardAtTop : CardScrolledToEnd);

        Assert.NotNull(await Page(device).CurrentAsync(CancellationToken.None));
        Assert.Equal(0, device.Restarts);
    }

    [Fact]
    public async Task Presses_back_when_a_hidden_screen_keeps_the_card_from_scrolling()
    {
        // The dump shows the card, but drags do nothing until Back closes what covers it.
        var dragsBeforeBack = 0;
        var device = new FakeDevice(d =>
        {
            if (d.Backs == 0) { dragsBeforeBack = d.Drags; return CardAtTop; }
            return d.Drags == dragsBeforeBack ? CardAtTop : CardScrolledToEnd;
        });

        var profile = await Page(device).CurrentAsync(CancellationToken.None);

        Assert.Equal(1, device.Backs);
        Assert.Equal("Ana", profile!.Name);
    }

    [Fact]
    public async Task Stops_when_the_card_still_does_not_scroll_after_two_backs()
    {
        var device = new FakeDevice(_ => CardAtTop);

        await Assert.ThrowsAsync<BumbleStopException>(() => Page(device).CurrentAsync(CancellationToken.None));
        Assert.Equal(2, device.Backs);
    }
}
