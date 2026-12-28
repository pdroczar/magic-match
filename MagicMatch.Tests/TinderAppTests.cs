using System.Security;
using System.Xml.Linq;
using MagicMatch.Core;
using MagicMatch.TinderApp;
using Microsoft.Extensions.Logging.Abstractions;

namespace MagicMatch.Tests;

/// <summary>Screens are made-up copies of the real Tinder dumps' structure (View ids), with made-up people.</summary>
public class TinderAppTests
{
    private const string Full = "[0,0][1080,2190]";
    private const string Inset = "[27,55][1053,2135]";
    private static readonly (int X, int Y) DeckPass = (337, 2069);
    private static readonly (int X, int Y) ProfilePass = (303, 2233);
    private static readonly (int X, int Y) ProfileLike = (778, 2233);
    private static readonly (int X, int Y) OpenProfileButton = (974, 1737);

    private static string N(string id, string bounds, string text = "", string desc = "", string children = "", string cls = "android.view.View") =>
        $"<node resource-id=\"{(id.Length == 0 ? "" : "com.tinder:id/" + id)}\" class=\"{cls}\" package=\"com.tinder\" " +
        $"text=\"{SecurityElement.Escape(text)}\" content-desc=\"{SecurityElement.Escape(desc)}\" bounds=\"{bounds}\">{children}</node>";

    private static string Dump(params string[] nodes) =>
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation=\"0\">" +
        N("", "[0,0][1080,2400]", children: string.Concat(nodes)) + "</hierarchy>";

    private static string Person(string name, int? age, int photos, string bounds, params string[] lines) =>
        N("", bounds, desc: $"Photo by {name}, 1 of {photos}", cls: "androidx.cardview.widget.CardView", children:
            N("headline_view", "[43,1685][911,1790]", children:
                N("recs_card_user_headline_name", "[43,1685][208,1790]", text: name) +
                (age is null ? "" : N("recs_card_user_headline_age", "[229,1686][315,1790]", text: age.ToString()!)) +
                N("recs_card_user_headline_verified_badge", "[336,1696][389,1790]", desc: "Verification badge")) +
            N("profile_action_button", "[911,1674][1037,1800]", desc: "Open profile") +
            string.Concat(lines.Select((l, i) => N(i == 0 ? "dynamic_text" : "text", $"[106,{1814 + i * 70}][460,{1870 + i * 70}]", text: l))));

    private static string Reminder(string name, string bounds) =>
        N("", bounds, cls: "androidx.cardview.widget.CardView", children:
            N("message_reminder_background", bounds, children:
                N("message_reminder_title", "[42,1843][1038,1969]", text: $"Reply to {name}?") +
                N("message_reminder_dismiss_button", "[42,2001][189,2148]", desc: "Close")));

    private static string Promo(string bounds, string main, string decline) =>
        N("", bounds, cls: "androidx.cardview.widget.CardView", children:
            N("merch_background", bounds, children:
                N("header", "[42,1304][1038,1571]", text: "A promo") +
                N("cta_primary", "[53,1854][1027,1980]", text: main) +
                N("cta_secondary", "[53,2001][1027,2127]", text: decline)));

    private static string Pair(string first, string second) =>
        N("", Full, cls: "androidx.cardview.widget.CardView", children:
            N("duos_name_row", "[42,1676][1038,1751]", desc: $"{first}, 31 years old, and {second}, 32 years old") +
            N("recs_card_user_headline_name", "[42,1676][182,1751]", text: first));

    private static string Stack(params string[] cards) =>
        N("recs_cardstack", Full, children: string.Concat(cards));

    private static string Gamepad =>
        N("recs_gamepad", "[0,1973][1080,2165]", children:
            N("gamepad_rewind", "[60,1996][207,2143]", desc: "Rewind") +
            N("gamepad_pass", "[241,1973][433,2165]", desc: "Pass") +
            N("gamepad_superlike", "[467,1996][614,2143]", desc: "Super Like") +
            N("gamepad_like", "[648,1973][840,2165]", desc: "Like"));

    private static string Tabs =>
        N("action_discovery", "[0,2190][216,2337]", desc: "Swipe", children:
            N("navigation_bar_item_large_label_view", "[59,2285][156,2324]", text: "Swipe")) +
        N("action_matches", "[648,2190][864,2337]", desc: "Chat");

    private static string Deck(params string[] cards) => Dump(Stack(cards), Gamepad, Tabs);

    private static string Expanded(string name, int? age, bool end, string under, params string[] texts) => Dump(
        N("user_rec_sparks_profile", "[0,0][1080,2400]", children:
            N("recs_card_user_headline_name", "[42,163][221,268]", text: age is null ? name : name + ",") +
            N("profile_action_button", "[912,152][1038,278]", desc: "Close profile") +
            string.Concat(texts.Select((t, i) => N("description", $"[42,{400 + i * 80}][1038,{460 + i * 80}]", text: t))) +
            N("first_impression_reply_cta_text", "[891,2175][996,2231]", text: "Reply") +
            (end ? N("", "[325,1581][755,1644]", text: $"Share {name}'s profile") + N("", "[403,1959][677,2022]", text: $"Report {name}") : "")),
        N("user_rec_profile_gamepad", "[0,2137][1080,2329]", children:
            N("gamepad_pass", "[207,2137][399,2329]", desc: "Pass") +
            N("gamepad_superlike", "[467,2160][614,2307]", desc: "Super Like") +
            N("gamepad_like", "[682,2137][874,2329]", desc: "Like")),
        Stack(under), Gamepad, Tabs);

    private sealed class FakeDevice(Func<FakeDevice, string> screen) : IDevice
    {
        public List<(int X, int Y)> Taps { get; } = [];
        public int Drags { get; private set; }
        public int Backs { get; private set; }

        public Task<string> DumpAsync(CancellationToken ct) => Task.FromResult(screen(this));
        public Task TapAsync(int x, int y, CancellationToken ct) { Taps.Add((x, y)); return Task.CompletedTask; }
        public Task DragAsync(int x1, int y1, int x2, int y2, CancellationToken ct) { Drags++; return Task.CompletedTask; }
        public Task BackAsync(CancellationToken ct) { Backs++; return Task.CompletedTask; }
        public Action<string>? OnShell { get; init; }
        public Task<string> ShellAsync(string command, CancellationToken ct) { OnShell?.Invoke(command); return Task.FromResult(""); }
        public Task ScreenshotAsync(string path, CancellationToken ct) => Task.CompletedTask;
    }

    private static AndroidTinderPage Page(IDevice device) =>
        new(TinderAppOptions.FromLookup(_ => null), device, NullLogger.Instance, (_, _) => Task.CompletedTask);

    [Fact]
    public void Reads_the_top_card_and_not_the_one_behind_it()
    {
        var screen = TinderScreen.Parse(Deck(Person("Ana", 26, 6, Full, "Lives in Miami", "7 miles away"), Person("Bia", 30, 3, Inset)));

        Assert.True(screen.OnSwipeTab);
        Assert.Equal("Ana", screen.Card!.Name);
        Assert.Equal(26, screen.Card.Age);
        Assert.Equal(6, screen.Card.PhotoCount);
        Assert.True(screen.Card.Verified);
        Assert.Equal(["Lives in Miami", "7 miles away"], screen.Card.Lines);
        Assert.Equal(OpenProfileButton, (screen.Card.OpenProfile!.Value.CenterX, screen.Card.OpenProfile.Value.CenterY));
        Assert.Equal(DeckPass, (screen.Pass!.Value.CenterX, screen.Pass.Value.CenterY));
    }

    [Fact]
    public void Buttons_of_the_card_behind_are_never_offered()
    {
        // The reminder and the promo are hidden under the top card, but still in the dump: tapping their buttons would
        // land on Rewind or Super Like.
        var screen = TinderScreen.Parse(Deck(Person("Ana", 26, 6, Full), Reminder("Carla", Inset)));
        Assert.Null(screen.ReminderClose);

        screen = TinderScreen.Parse(Deck(Person("Ana", 26, 6, Full), Promo(Inset, "Boost now", "No thanks")));
        Assert.Null(screen.Decline);
    }

    [Theory]
    [InlineData("No thanks")]
    [InlineData("Maybe later")]
    [InlineData("Skip")]
    public void A_promo_on_top_offers_its_decline_only(string decline)
    {
        var screen = TinderScreen.Parse(Deck(Promo(Full, "Add to profile", decline), Person("Ana", 26, 6, Inset)));

        Assert.Null(screen.Card);
        Assert.Equal(new Bounds(53, 2001, 1027, 2127), screen.Decline);
    }

    [Fact]
    public void A_promo_without_a_known_decline_offers_nothing()
    {
        var screen = TinderScreen.Parse(Deck(Promo(Full, "Boost now", "Get Platinum")));

        Assert.Null(screen.Decline);
    }

    [Fact]
    public void A_reminder_on_top_offers_its_close_button()
    {
        var screen = TinderScreen.Parse(Dump(Stack(Reminder("Carla", Full), Person("Ana", 26, 6, Inset)), Tabs));

        Assert.Null(screen.Card);
        Assert.Equal(new Bounds(42, 2001, 189, 2148), screen.ReminderClose);
        Assert.Null(screen.Rewind); // the reminder hides the buttons
    }

    [Fact]
    public void A_sheet_in_its_own_window_offers_its_decline()
    {
        var screen = TinderScreen.Parse(Dump(
            N("", "[0,0][1080,726]", desc: "Close sheet"),
            N("", "[42,1624][1038,1802]", text: "A new feature just dropped"),
            N("", "[307,2037][773,2097]", text: "Try it"),
            N("", "[402,2182][679,2242]", text: "Maybe later")));

        Assert.Equal(new Bounds(402, 2182, 679, 2242), screen.Decline);
    }

    [Fact]
    public void Double_date_pairs_are_group_cards()
    {
        var screen = TinderScreen.Parse(Deck(Pair("Ana", "Bia")));

        Assert.True(screen.Card!.Group);
    }

    [Fact]
    public void The_open_profile_gives_its_texts_end_and_own_buttons()
    {
        var screen = TinderScreen.Parse(Expanded("Ana", 26, end: true, Person("Ana", 26, 6, Full), "Long-term partner", "Loves the beach"));

        Assert.True(screen.Expanded);
        Assert.Equal("Ana", screen.ExpandedName); // "Ana," in the header when the age follows
        Assert.Equal(["Long-term partner", "Loves the beach"], screen.ProfileTexts);
        Assert.True(screen.ProfileEnd);
        Assert.Equal(ProfilePass, (screen.Pass!.Value.CenterX, screen.Pass.Value.CenterY));
        Assert.Equal(ProfileLike, (screen.Like!.Value.CenterX, screen.Like.Value.CenterY));
    }

    [Theory]
    [InlineData("7 miles away", 11.3)]
    [InlineData("1 mile away", 1.6)]
    [InlineData("12 km away", 12.0)]
    [InlineData("Less than a mile away", 1.6)]
    public void Reads_distances(string line, double km)
    {
        Assert.Equal(km, TinderScreen.DistanceKm(["Lives in Miami", line]));
    }

    [Fact]
    public void No_distance_when_none_is_shown()
    {
        Assert.Null(TinderScreen.DistanceKm(["Passport Mode"]));
    }

    [Fact]
    public async Task Reads_a_profile_to_its_end_and_likes_it_from_the_open_profile()
    {
        var liked = false;
        var device = new FakeDevice(d =>
        {
            if (liked) return Deck(Person("Bia", 30, 4, Full));
            if (d.Taps.Contains(ProfileLike)) { liked = true; return Deck(Person("Bia", 30, 4, Full)); }
            if (!d.Taps.Contains(OpenProfileButton)) return Deck(Person("Ana", 26, 6, Full, "Lives in Miami", "3 miles away"), Person("Bia", 30, 4, Inset));
            return d.Drags == 0
                ? Expanded("Ana", 26, end: false, Person("Ana", 26, 6, Full), "Long-term partner")
                : Expanded("Ana", 26, end: true, Person("Ana", 26, 6, Full), "Long-term partner", "Loves the beach");
        });
        var page = Page(device);

        var profile = await page.CurrentAsync(CancellationToken.None);
        Assert.Equal("Ana", profile!.Name);
        Assert.Equal(26, profile.Age);
        Assert.Equal(4.8, profile.DistanceKm);
        Assert.Equal(6, profile.PhotoCount);
        Assert.Equal("Long-term partner\nLoves the beach", profile.Bio);
        Assert.Equal(1, device.Drags);

        var vote = await page.VoteAsync(like: true, CancellationToken.None);
        Assert.Equal(new TinderAppVote(profile.Id, true), vote);
        Assert.DoesNotContain((133, 2069), device.Taps); // never Rewind
    }

    [Fact]
    public async Task A_vote_that_does_not_move_the_card_is_not_confirmed()
    {
        var device = new FakeDevice(d => d.Taps.Contains(OpenProfileButton) && !d.Taps.Contains(ProfilePass)
            ? Expanded("Ana", 26, end: true, Person("Ana", 26, 6, Full), "Hi")
            : Deck(Person("Ana", 26, 6, Full)));
        var page = Page(device);

        await page.CurrentAsync(CancellationToken.None);
        var vote = await page.VoteAsync(like: false, CancellationToken.None);

        Assert.Null(vote);
        Assert.Equal(1, device.Taps.Count(t => t == DeckPass)); // one retry from the deck, on the same card only
    }

    [Fact]
    public async Task Group_cards_are_passed_without_opening_them()
    {
        var device = new FakeDevice(d => d.Taps.Contains(DeckPass) ? Deck(Person("Bia", 30, 4, Full)) : Deck(Pair("Ana", "Carla")));
        var page = Page(device);
        var bot = new TinderAppBot(new TinderAppOptions { MaxProfilesPerExecution = 1 }, page, NullLogger.Instance, (_, _) => Task.CompletedTask);

        var summary = await bot.RunAsync();

        Assert.Equal(1, summary.Passes);
        Assert.DoesNotContain(OpenProfileButton, device.Taps);
    }

    [Fact]
    public void New_matches_skip_the_likes_tile()
    {
        var screen = XDocument.Parse(Dump(
            N("newMatchesRecyclerView", "[0,555][1080,974]", children:
                N("newMatchRowContainer", "[22,566][271,963]", children:
                    N("fastMatchLikesCountContainer", "[22,904][271,963]", children: N("fastMatchLikesCount", "[99,907][193,960]", text: "Likes"))) +
                N("", "[293,566][542,961]", children: N("newMatchAvatarAndNameContainer", "[295,566][541,961]", children:
                    N("matchNameContainer", "[295,908][541,961]", desc: "Ana", children: N("matchName", "[342,908][484,961]", text: "Ana"))))))).Root!;

        var matches = TinderGreeter.NewMatches(screen);

        Assert.Equal([new TinderGreeter.NewMatch("Ana", new Bounds(295, 566, 541, 961))], matches);
    }

    /// <summary>An empty chat that behaves like the app: the first letter and the second line move the focus off the box.</summary>
    [Theory]
    [InlineData(true, "", true)]
    [InlineData(false, "", false)] // the box never gets the focus back: nothing may be sent
    [InlineData(true, "Ana liked your photo", true)] // Tinder's own note, not a message
    [InlineData(true, "Hi there", false)] // she already wrote: the reply is not an opener
    [InlineData(true, "", true, "chat_text_message_content")] // an opener shown as an answer to her profile prompt
    public async Task Greets_a_new_match_though_the_box_drops_the_focus(bool refocuses, string bubble, bool greeted, string sentId = "chatTextMessageContent")
    {
        const string message = "Hey Ana! Beach or pool?";
        string text = "", sent = "";
        bool inChat = false, focused = false, everTyped = false;
        var strays = 0;
        var taps = 0;
        var device = new FakeDevice(d =>
        {
            for (; taps < d.Taps.Count; taps++)
            {
                var (x, y) = d.Taps[taps];
                if (!inChat) inChat = x is > 295 and < 541 && y is > 566 and < 961;
                else if (y < 250) { inChat = false; focused = false; }
                else if (x > 898 && text.Length > 0) { sent = text; text = ""; }
                else if (y > 2200) focused = !everTyped || refocuses;
            }
            if (!inChat)
                return Dump(N("newMatchesRecyclerView", "[0,555][553,974]", children: sent.Length > 0 ? "" :
                        N("newMatchAvatarAndNameContainer", "[295,566][541,961]", children: N("matchName", "[342,908][484,961]", text: "Ana"))),
                    N("navigation_bar_item_large_label_view", "[718,2285][794,2324]", text: "Chat"));
            var input = N("textMessageInput", text.Length > 0 ? "[147,2214][898,2312]" : "[147,2218][1059,2316]", text: text)
                .Replace("<node ", $"<node focused=\"{(focused ? "true" : "false")}\" ");
            return Dump(N("navigationView", "[0,85][158,243]", desc: "Exit chat"), N("textViewName", "[306,127][491,201]", text: "Ana"),
                N("emptyChatTitle", "[95,828][985,903]", text: "You matched with Ana"),
                bubble.Length > 0 ? N("chatTextMessageContent", "[147,2033][674,2148]", text: bubble) : "",
                sent.Length > 0 ? N(sentId, "[300,1900][1000,2000]", text: sent) : "",
                input, text.Length > 0 ? N("textMessageSendButton", "[898,2211][1059,2316]", text: "Send") : "");
        })
        {
            OnShell = c =>
            {
                if (!c.StartsWith("input text '")) return;
                var typed = c["input text '".Length..^1].Replace("%s", " ");
                if (!focused) { strays++; return; }
                foreach (var ch in typed)
                {
                    if (!focused) { strays += ch == ' ' ? 1 : 0; continue; } // a stray space opens her profile
                    text += ch;
                    if (text.Length is 1 or 14) { everTyped = true; focused = false; } // Send appears; a second line
                }
            }
        };
        var openers = Openers.Parse(message.Replace("Ana", "{{NAME}}"));

        var count = await new TinderGreeter(device, openers, NullLogger.Instance, (_, _) => Task.CompletedTask)
            .GreetAsync(10, new DelayRange(0, 0), dryRun: false, CancellationToken.None);

        Assert.Equal(greeted ? 1 : 0, count);
        Assert.Equal(greeted ? message : "", sent);
        Assert.Equal(0, strays);
    }

    [Fact]
    public void Options_read_tinder_filters_and_fall_back_to_bumble()
    {
        var env = new Dictionary<string, string> { ["TINDER_MAX_DISTANCE_KM"] = "80", ["BUMBLE_MAX_AGE"] = "60", ["TINDER_DRY_RUN"] = "true" };

        var options = TinderAppOptions.FromLookup(k => env.GetValueOrDefault(k));

        Assert.Equal(80, options.Criteria.MaxDistanceKm);
        Assert.Equal(60, options.Criteria.MaxAge);
        Assert.True(options.DryRun);
        Assert.Empty(options.Validate());
    }
}

public class PassLimitTests
{
    [Theory]
    [InlineData("12", 12)]
    [InlineData("8.5", 8.5)]
    [InlineData(null, PassLimit.DefaultMinutes)]
    [InlineData("", PassLimit.DefaultMinutes)]
    [InlineData("0", PassLimit.DefaultMinutes)]
    [InlineData("600", PassLimit.DefaultMinutes)]
    [InlineData("NaN", PassLimit.DefaultMinutes)]
    public void Parse_uses_the_value_only_when_it_is_sensible(string? value, double minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), PassLimit.Parse(value));
}
