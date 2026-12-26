using System.Security;
using MagicMatch.Core;
using MagicMatch.Hinge;
using Microsoft.Extensions.Logging.Abstractions;

namespace MagicMatch.Tests;

/// <summary>Screens are made-up copies of the real Hinge dumps' structure (Compose: labels, no resource ids).</summary>
public class HingeTests
{
    private const string CardBounds = "[0,930][1080,2179]";
    private static readonly (int X, int Y) HeartOnPrompt = (938, 1571);
    private static readonly (int X, int Y) SendPriorityLike = (687, 1482);
    private static readonly (int X, int Y) RoseButton = (226, 1482);
    private static readonly (int X, int Y) SkipButton = (116, 2063);
    private static readonly (int X, int Y) LikeAnyway = (540, 2200);

    private static string N(string cls, string bounds, string text = "", string desc = "", bool scroll = false, string children = "") =>
        $"<node class=\"{cls}\" package=\"co.hinge.app\" text=\"{SecurityElement.Escape(text)}\" content-desc=\"{SecurityElement.Escape(desc)}\" " +
        $"scrollable=\"{(scroll ? "true" : "false")}\" bounds=\"{bounds}\">{children}</node>";

    private static string Dump(params string[] nodes) =>
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation=\"0\">" +
        N("android.widget.FrameLayout", "[0,0][1080,2400]", children: string.Concat(nodes)) + "</hierarchy>";

    private static string Tabs => N("android.view.View", "[0,2179][216,2337]", desc: "Discover") +
                                  N("android.view.View", "[648,2179][864,2337]", desc: "Matches");

    private static string Skip(string name) => N("android.widget.Button", "[53,2000][179,2126]", desc: $"Skip {name}");

    private static string Vital(string label, string value, int left) =>
        N("android.view.View", $"[{left},1739][{left + 200},1886]", children:
            N("android.view.View", $"[{left},1781][{left + 63},1832]", desc: label) +
            N("android.widget.TextView", $"[{left + 95},1787][{left + 150},1838]", text: value));

    private static string Top(string name, string prompt, string age = "29", string gender = "Woman") => Dump(
        N("android.view.View", CardBounds, scroll: true, children:
            N("android.widget.ImageView", "[53,930][1027,1500]", desc: $"{name}'s photo") +
            N("android.widget.Button", "[875,1352][1001,1478]", desc: "Like photo") +
            N("android.view.View", "[53,1530][1027,1700]", desc: $"Prompt: {prompt}") +
            N("android.view.View", "[53,1713][1027,1912]", scroll: true, children:
                Vital("Age", age, 85) + Vital("Gender", gender, 313))),
        N("android.widget.TextView", "[53,722][270,812]", text: name),
        N("android.widget.Button", "[270,719][396,830]", desc: "Selfie Verified"),
        N("android.widget.Button", "[938,719][1064,830]", desc: "More"),
        Skip(name), Tabs);

    private static string Scrolled(string name, string prompt) => Dump(
        N("android.view.View", "[0,254][1080,2179]", scroll: true, children:
            N("android.view.View", "[53,841][1027,1660]", desc: $"Prompt: {prompt}") +
            N("android.widget.Button", "[875,1508][1001,1634]", desc: "Like prompt") +
            N("android.view.View", "[53,1713][1027,1912]", scroll: true, children:
                Vital("Job", "Nurse", 85))),
        N("android.widget.Button", "[938,132][1064,258]", desc: "More"),
        Skip(name), Tabs);

    private static string Sheet(string name) => Dump(
        N("android.view.View", "[0,254][1080,2179]", scroll: true, children:
            N("android.view.View", "[95,1218][985,1396]", desc: "Edit comment") +
            N("android.widget.Button", "[95,1428][358,1537]", desc: "Send a Rose") +
            N("android.widget.Button", "[390,1428][985,1537]", desc: "Send priority like")),
        Skip(name), Tabs);

    private static readonly string RoseUpsell = Dump(
        N("android.widget.TextView", "[208,1639][872,1733]", text: "Send a Rose instead?"),
        N("android.widget.TextView", "[89,1775][991,1892]", text: "Upgrade your Like to a Rose to be seen first and increase your chance of a match."),
        N("android.view.View", "[359,1981][720,2107]", children: N("android.widget.TextView", "[422,2018][657,2069]", text: "Send a Rose")),
        N("android.view.View", "[306,2138][774,2264]", children: N("android.widget.TextView", "[369,2175][711,2226]", text: "Send Like anyway")));

    private static readonly string EmptyDiscover = Dump(
        N("android.widget.TextView", "[100,900][980,1000]", text: "You've seen everyone for now"), Tabs);

    private sealed class FakeDevice(Func<FakeDevice, string> screen) : IDevice
    {
        public List<(int X, int Y)> Taps { get; } = [];
        public int Drags { get; private set; }
        public int Backs { get; private set; }

        public Task<string> DumpAsync(CancellationToken ct) => Task.FromResult(screen(this));
        public Task TapAsync(int x, int y, CancellationToken ct) { Taps.Add((x, y)); return Task.CompletedTask; }
        public Task DragAsync(int x1, int y1, int x2, int y2, CancellationToken ct) { Drags++; return Task.CompletedTask; }
        public Task BackAsync(CancellationToken ct) { Backs++; return Task.CompletedTask; }
        public Action<string>? OnShell { get; set; }
        public Task<string> ShellAsync(string command, CancellationToken ct) { OnShell?.Invoke(command); return Task.FromResult(""); }
        public Task ScreenshotAsync(string path, CancellationToken ct) => Task.CompletedTask;
    }

    private static AndroidHingePage Page(IDevice device) =>
        new(HingeOptions.FromLookup(_ => null), device, NullLogger.Instance, (_, _) => Task.CompletedTask);

    [Fact]
    public void Parses_the_card_at_its_top()
    {
        var screen = HingeScreen.Parse(Top("Ana", "My simple pleasures. Answer: coffee"));

        Assert.True(screen.OnDeck);
        Assert.True(screen.AtTop);
        Assert.Equal("Ana", screen.Name);
        Assert.True(screen.Verified);
        Assert.Equal("29", screen.Vitals["Age"]);
        Assert.Equal("Woman", screen.Vitals["Gender"]);
        Assert.Equal(["Prompt: My simple pleasures. Answer: coffee"], screen.Prompts);
        Assert.Equal(new Bounds(0, 930, 1080, 2179), screen.Card);
        Assert.Single(screen.LikeButtons);
    }

    [Fact]
    public void A_scrolled_card_is_not_at_its_top()
    {
        var screen = HingeScreen.Parse(Scrolled("Ana", "Second prompt"));

        Assert.True(screen.OnDeck);
        Assert.False(screen.AtTop);
        Assert.Equal("Nurse", screen.Vitals["Job"]);
    }

    [Fact]
    public void The_like_sheet_offers_the_send_button_and_never_the_rose()
    {
        var screen = HingeScreen.Parse(Sheet("Ana"));

        Assert.Equal(SendPriorityLike, (screen.SendLike!.Value.CenterX, screen.SendLike.Value.CenterY));
    }

    [Fact]
    public async Task Reads_the_whole_card_and_merges_its_frames()
    {
        var device = new FakeDevice(d => d.Drags == 0 ? Top("Ana", "First") : Scrolled("Ana", "Second"));

        var profile = await Page(device).CurrentAsync(CancellationToken.None);

        Assert.Equal("Ana", profile!.Name);
        Assert.Equal(29, profile.Age);
        Assert.Equal(["Prompt: First", "Prompt: Second"], profile.Prompts);
        Assert.Equal(2, device.Drags); // one scroll to the second frame, one more that no longer moves
    }

    [Fact]
    public async Task Likes_with_the_send_button_declines_the_rose_upsell_and_sees_the_next_card()
    {
        var sent = false;
        var device = new FakeDevice(d =>
        {
            if (d.Taps.Contains(LikeAnyway)) return Top("Bia", "Another person");
            if (d.Taps.Contains(SendPriorityLike)) { sent = true; return RoseUpsell; }
            if (d.Taps.Contains(HeartOnPrompt)) return Sheet("Ana");
            return d.Drags == 0 ? Top("Ana", "First") : Scrolled("Ana", "Second");
        });
        var page = Page(device);
        var profile = await page.CurrentAsync(CancellationToken.None);

        var vote = await page.VoteAsync(like: true, CancellationToken.None);

        Assert.True(sent);
        Assert.Equal(new HingeVote(profile!.Id, true), vote);
        Assert.DoesNotContain(RoseButton, device.Taps);
        Assert.Equal([HeartOnPrompt, SendPriorityLike, LikeAnyway], device.Taps);
        Assert.Equal(0, device.Backs);
    }

    private static readonly string TooManyWaiting = Dump(
        N("android.view.View", "[0,2337][1080,2400]", desc: "Close sheet"),
        N("android.widget.TextView", "[89,1432][991,1619]", text: "Too many people are waiting for your reply"),
        N("android.widget.TextView", "[89,1661][991,1904]", text: "8 or more people are waiting for your response. Reply or end the conversation with these matches, then you can send likes. Research shows this leads to more dates."),
        N("android.widget.TextView", "[406,2030][674,2081]", text: "View matches"),
        N("android.widget.TextView", "[448,2171][633,2216]", text: "Learn more"));

    private static readonly string MatchScreen = Dump(
        N("android.widget.TextView", "[89,600][991,700]", text: "It's a match!"));

    /// <summary>A like on Ana that opens <paramref name="answer"/>; Back from it shows <paramref name="afterBack"/>.</summary>
    private static FakeDevice LikeAnsweredWith(string answer, string afterBack) => new(d =>
        d.Backs > 0 ? afterBack :
        d.Taps.Contains(SendPriorityLike) ? answer :
        d.Taps.Contains(HeartOnPrompt) ? Sheet("Ana") :
        d.Drags == 0 ? Top("Ana", "First") : Scrolled("Ana", "Second"));

    [Fact]
    public async Task Too_many_waiting_replies_is_not_a_match_and_ends_the_run_without_a_vote()
    {
        var device = LikeAnsweredWith(TooManyWaiting, Sheet("Ana"));
        var page = Page(device);

        var summary = await new HingeBot(HingeOptions.FromLookup(k => k == "HINGE_MAX_AGE" ? "60" : null), page, NullLogger.Instance, (_, _) => Task.CompletedTask)
            .RunAsync();

        Assert.Equal((1, 0, 0), (summary.Seen, summary.Likes, summary.Skips));
        Assert.Equal(0, page.Matches);
        Assert.Equal([HeartOnPrompt, SendPriorityLike], device.Taps); // never "View matches", and the card is not skipped
        Assert.Equal(1, device.Backs);
    }

    [Fact]
    public async Task A_match_counts_once_the_card_is_gone()
    {
        var page = Page(LikeAnsweredWith(MatchScreen, Top("Bia", "Another person")));
        var profile = await page.CurrentAsync(CancellationToken.None);

        Assert.Equal(new HingeVote(profile!.Id, true), await page.VoteAsync(like: true, CancellationToken.None));
        Assert.Equal(1, page.Matches);
    }

    [Fact]
    public async Task A_screen_that_only_talks_about_matches_still_stops_the_run_and_says_what_it_was()
    {
        var paywall = Dump(N("android.widget.TextView", "[89,600][991,700]", text: "You're out of likes. Upgrade for more matches"));
        var page = Page(LikeAnsweredWith(paywall, Scrolled("Ana", "Second")));
        await page.CurrentAsync(CancellationToken.None);

        var stop = await Assert.ThrowsAsync<HingeStopException>(() => page.VoteAsync(like: true, CancellationToken.None));

        Assert.Contains("out of likes", stop.Message);
        Assert.Equal(0, page.Matches);
    }

    [Fact]
    public async Task Scrolls_back_when_no_heart_is_fully_on_screen_and_knows_video_prompt_hearts()
    {
        var cutOff = Dump(
            N("android.view.View", "[0,254][1080,2179]", scroll: true, children:
                N("android.view.View", "[53,254][1027,1100]", desc: "Prompt: Second") +
                N("android.widget.Button", "[875,2100][1001,2226]", desc: "Like photo")),
            N("android.widget.Button", "[938,132][1064,258]", desc: "More"), Skip("Ana"), Tabs);
        var visible = Dump(
            N("android.view.View", "[0,254][1080,2179]", scroll: true, children:
                N("android.widget.Button", "[875,1628][1001,1754]", desc: "Like video prompt")),
            N("android.widget.Button", "[938,132][1064,258]", desc: "More"), Skip("Ana"), Tabs);
        var device = new FakeDevice(d =>
            d.Taps.Count > 0 ? Top("Bia", "Another person") :
            d.Drags == 0 ? Top("Ana", "First") : d.Drags <= 2 ? cutOff : visible);
        var page = Page(device);
        await page.CurrentAsync(CancellationToken.None);

        // The sheet never shows here, so the run stops before sending; what matters is which heart was tapped.
        await Assert.ThrowsAsync<HingeStopException>(() => page.VoteAsync(like: true, CancellationToken.None));

        Assert.Equal((938, 1691), device.Taps[0]);
    }

    [Fact]
    public async Task Skips_with_the_cards_own_button()
    {
        var device = new FakeDevice(d =>
            d.Taps.Contains(SkipButton) ? Top("Bia", "Another person") : d.Drags == 0 ? Top("Ana", "First") : Scrolled("Ana", "Second"));
        var page = Page(device);
        var profile = await page.CurrentAsync(CancellationToken.None);

        var vote = await page.VoteAsync(like: false, CancellationToken.None);

        Assert.Equal(new HingeVote(profile!.Id, false), vote);
        Assert.Equal([SkipButton], device.Taps);
    }

    [Fact]
    public async Task A_skip_that_leaves_the_same_card_is_not_a_vote()
    {
        var device = new FakeDevice(d => d.Drags == 0 ? Top("Ana", "First") : Scrolled("Ana", "Second"));
        var page = Page(device);
        await page.CurrentAsync(CancellationToken.None);

        Assert.Null(await page.VoteAsync(like: false, CancellationToken.None));
    }

    private static readonly string SomethingWentWrong = Dump(
        N("android.widget.TextView", "[274,1385][806,1453]", text: "Something went wrong"),
        N("android.widget.TextView", "[106,1474][974,1574]", text: "Oops, something's gone wrong. Let's give it another try."),
        N("android.view.View", "[300,1680][780,1770]", children: N("android.widget.TextView", "[454,1700][627,1751]", text: "Try again")),
        Tabs);

    [Fact]
    public async Task Taps_try_again_when_hinge_says_something_went_wrong()
    {
        var device = new FakeDevice(d => d.Taps.Count == 0 ? SomethingWentWrong : d.Drags == 0 ? Top("Ana", "First") : Scrolled("Ana", "Second"));

        var profile = await Page(device).CurrentAsync(CancellationToken.None);

        Assert.Equal("Ana", profile!.Name);
        Assert.Equal([(540, 1725)], device.Taps);
    }

    [Fact]
    public async Task Gives_up_retrying_after_a_few_tries()
    {
        var device = new FakeDevice(_ => SomethingWentWrong);
        var page = Page(device);

        for (var i = 0; i < 3; i++) await page.CurrentAsync(CancellationToken.None);

        Assert.Equal(3, device.Taps.Count);
    }

    private static readonly string LikeTip =
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation=\"0\">" +
        "<node class=\"android.widget.FrameLayout\" package=\"co.hinge.app\" resource-id=\"android:id/content\" text=\"\" content-desc=\"\" bounds=\"[0,0][1080,2400]\">" +
        "<node class=\"android.widget.TextView\" package=\"co.hinge.app\" resource-id=\"co.hinge.app:id/dialog_title\" text=\"See someone you're into? Send a like to help us learn your type.\" content-desc=\"\" bounds=\"[105,334][975,910]\" />" +
        "<node class=\"android.widget.Button\" package=\"co.hinge.app\" resource-id=\"co.hinge.app:id/dialog_primary_button\" text=\"OK\" content-desc=\"\" bounds=\"[105,910][854,1127]\" />" +
        "</node></hierarchy>";

    [Fact]
    public async Task Acknowledges_a_one_button_tip_and_reads_the_card_behind_it()
    {
        var device = new FakeDevice(d => d.Taps.Count == 0 ? LikeTip : d.Drags == 0 ? Top("Ana", "First") : Scrolled("Ana", "Second"));

        var profile = await Page(device).CurrentAsync(CancellationToken.None);

        Assert.Equal("Ana", profile!.Name);
        Assert.Equal([(479, 1018)], device.Taps);
    }

    [Fact]
    public void A_tip_with_two_buttons_is_not_acknowledged()
    {
        var twoButtons = LikeTip.Replace("</node></hierarchy>",
            "<node class=\"android.widget.Button\" package=\"co.hinge.app\" resource-id=\"co.hinge.app:id/dialog_secondary_button\" text=\"Upgrade\" content-desc=\"\" bounds=\"[105,1127][854,1300]\" /></node></hierarchy>");

        Assert.Null(HingeScreen.Parse(twoButtons).TipOk);
    }

    private static readonly string NotificationsNotice = Dump(
        N("android.widget.Button", "[0,136][1080,2337]", desc: "Close"),
        N("android.widget.TextView", "[196,1135][884,1412]", text: "Control which matches you hear from"),
        N("android.widget.TextView", "[196,1438][884,1681]", text: "We get it, notifications can be overwhelming."),
        N("android.widget.TextView", "[509,1807][570,1858]", text: "OK"));

    [Fact]
    public async Task Taps_ok_on_a_notice_whose_close_covers_the_whole_screen()
    {
        var device = new FakeDevice(d => d.Taps.Count == 0 ? NotificationsNotice : d.Drags == 0 ? Top("Ana", "First") : Scrolled("Ana", "Second"));

        var profile = await Page(device).CurrentAsync(CancellationToken.None);

        Assert.Equal("Ana", profile!.Name);
        Assert.Equal([(539, 1832)], device.Taps);
    }

    [Fact]
    public void Never_acknowledges_a_notice_that_sells_something()
    {
        var rose = NotificationsNotice.Replace("Control which matches you hear from", "Send a Rose to stand out");

        Assert.Null(HingeScreen.Parse(rose).TipOk);
    }

    private static readonly string PromptFeedbackSheet = Dump(
        N("android.view.View", "[0,0][1080,607]", desc: "Close sheet"),
        N("android.widget.TextView", "[89,1483][991,1670]", text: "Bring out your best using Prompt Feedback"),
        N("android.widget.TextView", "[399,2018][681,2069]", text: "View feedback"),
        N("android.widget.TextView", "[444,2175][636,2226]", text: "No thanks"));

    [Fact]
    public async Task Says_no_thanks_to_a_promo_sheet_and_never_opens_it()
    {
        var device = new FakeDevice(d => d.Taps.Count == 0 ? PromptFeedbackSheet : d.Drags == 0 ? Top("Ana", "First") : Scrolled("Ana", "Second"));

        var profile = await Page(device).CurrentAsync(CancellationToken.None);

        Assert.Equal("Ana", profile!.Name);
        Assert.Equal([(540, 2200)], device.Taps);
    }

    [Fact]
    public async Task Restarts_the_app_when_only_a_stuck_sheet_layer_is_left()
    {
        var restarted = false;
        var device = new FakeDevice(d => !restarted ? Dump(N("android.view.View", "[0,0][1080,2400]", desc: "Close sheet")) : d.Drags == 0 ? Top("Ana", "First") : Scrolled("Ana", "Second"));
        device.OnShell = c => restarted |= c.StartsWith("am force-stop", StringComparison.Ordinal);

        var profile = await Page(device).CurrentAsync(CancellationToken.None);

        Assert.Equal("Ana", profile!.Name);
        Assert.True(restarted);
    }

    [Fact]
    public void A_name_with_a_trailing_space_still_finds_the_top_of_the_card()
    {
        // Hinge labels the buttons "Skip Ana " when the profile name ends in a space, but the header shows "Ana".
        var screen = HingeScreen.Parse(Top("Ana", "First").Replace("Skip Ana", "Skip Ana "));

        Assert.Equal("Ana", screen.Name);
        Assert.True(screen.AtTop);
    }

    [Fact]
    public async Task An_empty_Discover_ends_the_run()
    {
        var page = Page(new FakeDevice(_ => EmptyDiscover));

        Assert.Null(await page.CurrentAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Stops_on_a_screen_it_does_not_know()
    {
        var page = Page(new FakeDevice(_ => Dump(N("android.widget.TextView", "[0,0][1080,200]", text: "Something new"))));

        await Assert.ThrowsAsync<HingeStopException>(() => page.CurrentAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("Woman", "Answer: coffee", true)]
    [InlineData("Trans woman", "Answer: coffee", false)]
    [InlineData("Woman", "Answer: check my OnlyFans", false)]
    public void The_keyword_filter_reads_prompts_and_gender(string gender, string prompt, bool like)
    {
        var reading = new HingeCardReading();
        reading.Add(HingeScreen.Parse(Top("Ana", prompt, gender: gender)));
        var options = HingeOptions.FromLookup(k => k switch
        {
            "HINGE_MIN_AGE" => "18", "HINGE_MAX_AGE" => "60", "HINGE_MIN_NAME_LENGTH" => "0",
            "HINGE_BIO_EXCLUDE_KEYWORDS" => "trans;onlyfans", _ => null,
        });

        Assert.Equal(like, new ProfileFilter(options.Criteria).Evaluate(reading.ToProfile().ToFacts()).Like);
    }

    [Fact]
    public void Criteria_fall_back_to_bumble_then_tinder()
    {
        var options = HingeOptions.FromLookup(k => k switch
        {
            "BUMBLE_MAX_AGE" => "60", "TINDER_MIN_AGE" => "18", "HINGE_MIN_PHOTOS" => "3", _ => null,
        });

        Assert.Equal(18, options.Criteria.MinAge);
        Assert.Equal(60, options.Criteria.MaxAge);
        Assert.Equal(3, options.Criteria.MinPhotos);
    }

    [Fact]
    public void A_card_that_changes_while_read_stops_the_run()
    {
        var reading = new HingeCardReading();
        reading.Add(HingeScreen.Parse(Top("Ana", "First")));

        Assert.Throws<HingeStopException>(() => reading.Add(HingeScreen.Parse(Scrolled("Bia", "Other"))));
    }
}
