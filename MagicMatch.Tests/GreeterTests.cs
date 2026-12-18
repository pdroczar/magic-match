using System.Security;
using MagicMatch.Bumble;
using MagicMatch.Core;
using MagicMatch.Hinge;
using Microsoft.Extensions.Logging.Abstractions;

namespace MagicMatch.Tests;

/// <summary>Sending openers to new Bumble and Hinge matches. Names are made up.</summary>
public class GreeterTests
{
    private static readonly Openers OneOpener = Openers.Parse("Hey {{NAME}}! I'm only in Miami for a few days — what's the one place a local would never let me skip? 🌴");
    private const string Expected = "Hey Ana! I'm only in Miami for a few days - what's the one place a local would never let me skip?";
    private static readonly DelayRange NoPause = new(0, 0);
    private static readonly Func<TimeSpan, CancellationToken, Task> NoDelay = (_, _) => Task.CompletedTask;

    private sealed class FakeDevice(Func<FakeDevice, string> screen) : IDevice
    {
        public List<string> Shell { get; } = [];
        public List<(int X, int Y)> Taps { get; } = [];
        public int Backs { get; private set; }
        public int Drags { get; private set; }
        public bool Typed => Shell.Any(c => c.StartsWith("input text", StringComparison.Ordinal));

        public Task<string> DumpAsync(CancellationToken ct) => Task.FromResult(screen(this));
        public Task TapAsync(int x, int y, CancellationToken ct) { Taps.Add((x, y)); return Task.CompletedTask; }
        public Task DragAsync(int x1, int y1, int x2, int y2, CancellationToken ct) { Drags++; return Task.CompletedTask; }
        public Task BackAsync(CancellationToken ct) { Backs++; return Task.CompletedTask; }
        public Task<string> ShellAsync(string command, CancellationToken ct) { Shell.Add(command); return Task.FromResult(""); }
        public Task ScreenshotAsync(string path, CancellationToken ct) => Task.CompletedTask;
    }

    private static string N(string package, string cls, string bounds, string text = "", string desc = "", string id = "") =>
        $"<node class=\"{cls}\" package=\"{package}\" resource-id=\"{id}\" text=\"{SecurityElement.Escape(text)}\" " +
        $"content-desc=\"{SecurityElement.Escape(desc)}\" scrollable=\"false\" bounds=\"{bounds}\" />";

    private static string Dump(string package, params string[] nodes) =>
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation=\"0\">" +
        $"<node class=\"android.widget.FrameLayout\" package=\"{package}\" resource-id=\"\" text=\"\" content-desc=\"\" bounds=\"[0,0][1080,2400]\">" +
        string.Concat(nodes) + "</node></hierarchy>";

    // ---------- Openers ----------

    [Fact]
    public void Openers_become_plain_text_the_emulator_can_type()
    {
        Assert.Equal(Expected, OneOpener.For("Ana"));
        Assert.Equal("Brazilian here, just landed in Miami What now?", Openers.Typeable("Brazilian here, just landed in Miami 🇧🇷 What now?"));
        Assert.Equal("100 sure", Openers.Typeable("100% sure"));
    }

    [Fact]
    public void Typing_escapes_spaces_and_quotes_for_the_device_shell()
    {
        Assert.Equal("input text 'I'\\''m%shere?%s(yes)'", Openers.InputTextCommand("I'm here? (yes)"));
    }

    [Fact]
    public void Comments_and_blank_lines_are_not_openers()
    {
        var openers = Openers.Parse("# my openers\n\nHi {{NAME}}!\n   \n");
        Assert.Equal(["Hi {{NAME}}!"], openers.Lines);
    }

    // ---------- Bumble ----------

    private const string B = "com.bumble.app";

    private static string BumbleChats(params string[] matches) => Dump(B,
        [
            N(B, "android.widget.TextView", "[0,325][308,384]", text: "Your matches", id: $"{B}:id/connections_expiringConnectionsTitle"),
            .. matches.Select((m, i) => N(B, "android.widget.Button", $"[{42 + i * 242},405][{252 + i * 242},615]", desc: $"{m}, Date, match", id: $"{B}:id/connectionItem_ringView")),
            N(B, "android.widget.TextView", "[42,669][159,728]", text: "Chats", id: $"{B}:id/connections_connectionsTitleValue"),
            N(B, "android.widget.Button", "[32,1006][237,1211]", desc: "Bia, Date, match", id: $"{B}:id/connectionItem_ringView"),
        ]);

    private static string BumbleChat(string name, string box = "Aa", bool empty = true, string? sent = null) => Dump(B,
        [
            N(B, "android.widget.TextView", "[274,180][482,239]", text: name, id: $"{B}:id/chatToolbar_title"),
            empty ? N(B, "android.widget.TextView", "[179,1832][754,1891]", text: "You get one message to start") : "",
            sent is null ? "" : N(B, "android.widget.TextView", "[264,672][1022,960]", text: sent),
            N(B, "android.widget.EditText", "[105,2226][891,2321]", text: box, id: $"{B}:id/chatInput_text"),
            box == "Aa" ? "" : N(B, "android.widget.Button", "[996,2242][1059,2305]", desc: "Send message", id: $"{B}:id/chatInput_button_send"),
        ]);

    private static BumbleGreeter Bumble(IDevice device) => new(device, OneOpener, NullLogger.Instance, NoDelay);

    [Fact]
    public async Task Bumble_sends_one_opener_to_a_new_match_and_checks_it_went()
    {
        var device = new FakeDevice(d =>
            d.Backs > 0 ? BumbleChats() :
            d.Taps.Count == 0 ? BumbleChats("Ana") :
            d.Taps.Count < 3 ? (d.Typed ? BumbleChat("Ana", box: Expected) : BumbleChat("Ana")) :
            BumbleChat("Ana", empty: false, sent: Expected));

        var sent = await Bumble(device).GreetAsync(10, NoPause, dryRun: false, CancellationToken.None);

        Assert.Equal(1, sent);
        Assert.Equal((147, 510), device.Taps[0]); // the ring in "Your matches", never the "Chats" list below
        Assert.Single(device.Shell, c => c.StartsWith("input text", StringComparison.Ordinal));
        Assert.Equal((1027, 2273), device.Taps[2]); // send
    }

    [Fact]
    public async Task Bumble_never_types_into_a_chat_that_already_has_messages()
    {
        var device = new FakeDevice(d => d.Backs > 0 ? BumbleChats() : d.Taps.Count == 0 ? BumbleChats("Ana") : BumbleChat("Ana", empty: false));

        Assert.Equal(0, await Bumble(device).GreetAsync(10, NoPause, dryRun: false, CancellationToken.None));
        Assert.False(device.Typed);
    }

    [Fact]
    public async Task Bumble_never_sends_when_the_chat_is_someone_else()
    {
        var device = new FakeDevice(d => d.Backs > 0 ? BumbleChats() : d.Taps.Count == 0 ? BumbleChats("Ana") : BumbleChat("Carla"));

        Assert.Equal(0, await Bumble(device).GreetAsync(10, NoPause, dryRun: false, CancellationToken.None));
        Assert.False(device.Typed);
    }

    [Fact]
    public async Task Bumble_does_not_send_when_the_box_holds_other_text()
    {
        var device = new FakeDevice(d =>
            d.Backs > 0 ? BumbleChats() :
            d.Taps.Count == 0 ? BumbleChats("Ana") :
            d.Typed ? BumbleChat("Ana", box: "Hey Ana! I'm only in Mia") : BumbleChat("Ana"));

        Assert.Equal(0, await Bumble(device).GreetAsync(10, NoPause, dryRun: false, CancellationToken.None));
        Assert.Equal(2, device.Taps.Count); // the ring and the box; never send
    }

    [Fact]
    public async Task Bumble_dry_run_sends_nothing()
    {
        var device = new FakeDevice(d => d.Backs > 0 ? BumbleChats() : d.Taps.Count == 0 ? BumbleChats("Ana") : BumbleChat("Ana"));

        Assert.Equal(0, await Bumble(device).GreetAsync(10, NoPause, dryRun: true, CancellationToken.None));
        Assert.False(device.Typed);
    }

    // ---------- Hinge ----------

    private const string H = "co.hinge.app";

    private static string HingeMatches(params string[] names) => Dump(H,
        [
            N(H, "android.widget.TextView", "[53,307][338,397]", text: "Matches"),
            .. names.SelectMany((n, i) => new[]
            {
                N(H, "android.widget.TextView", $"[269,{726 + i * 251}][343,{777 + i * 251}]", text: n),
                N(H, "android.widget.TextView", $"[456,{733 + i * 251}][556,{771 + i * 251}]", text: "Signals"),
                N(H, "android.view.View", $"[853,{722 + i * 251}][1027,{782 + i * 251}]", desc: "Start chat Badge"),
            }),
            N(H, "android.widget.TextView", "[269,1730][409,1781]", text: "Bia"), // a chat already going: no badge
            N(H, "android.view.View", "[648,2179][864,2337]", desc: "Matches"),
        ]);

    private static string HingeChat(string name, string box = "", bool empty = true, string? sent = null) => Dump(H,
        [
            N(H, "android.widget.TextView", "[467,163][559,227]", text: name),
            empty ? N(H, "android.widget.TextView", "[317,1970][763,2021]", text: $"Start the chat with {name}") : "",
            sent is null ? "" : N(H, "android.view.View", "[253,1760][1017,2004]", desc: $" You: {sent}. "),
            N(H, "android.widget.EditText", "[32,2185][906,2311]", text: box),
            box.Length == 0 ? "" : N(H, "android.widget.Button", "[933,2184][1059,2310]", desc: "Send message"),
        ]);

    private static HingeGreeter Hinge(IDevice device) => new(device, OneOpener, NullLogger.Instance, NoDelay);

    [Fact]
    public async Task Hinge_starts_the_chat_with_a_new_match_and_checks_it_went()
    {
        var device = new FakeDevice(d =>
            d.Backs > 0 ? HingeMatches() :
            d.Taps.Count == 0 ? HingeMatches("Ana") :
            d.Taps.Count < 3 ? (d.Typed ? HingeChat("Ana", box: Expected) : HingeChat("Ana")) :
            HingeChat("Ana", empty: false, sent: Expected));

        var sent = await Hinge(device).GreetAsync(10, NoPause, dryRun: false, CancellationToken.None);

        Assert.Equal(1, sent);
        Assert.Equal((540, 751), device.Taps[0]); // Ana's row
        Assert.Equal((996, 2247), device.Taps[2]); // send
    }

    [Fact]
    public async Task Hinge_skips_a_chat_that_was_already_started()
    {
        var device = new FakeDevice(d => d.Backs > 0 ? HingeMatches() : d.Taps.Count == 0 ? HingeMatches("Ana") : HingeChat("Ana", empty: false));

        Assert.Equal(0, await Hinge(device).GreetAsync(10, NoPause, dryRun: false, CancellationToken.None));
        Assert.False(device.Typed);
    }

    [Fact]
    public async Task Hinge_handles_a_trailing_space_in_the_name()
    {
        var device = new FakeDevice(d =>
            d.Backs > 0 ? HingeMatches() :
            d.Taps.Count == 0 ? HingeMatches("Ana ") :
            d.Taps.Count < 3 ? (d.Typed ? HingeChat("Ana ", box: Expected) : HingeChat("Ana ")) :
            HingeChat("Ana ", empty: false, sent: Expected));

        Assert.Equal(1, await Hinge(device).GreetAsync(10, NoPause, dryRun: false, CancellationToken.None));
    }

    [Fact]
    public async Task Hinge_leaves_a_match_with_a_note_for_a_personal_reply()
    {
        var note = Dump(H,
            N(H, "android.widget.TextView", "[200,1202][881,1283]", text: "You matched with Ana"),
            N(H, "android.widget.TextView", "[126,1304][954,1421]", text: "Ana has something to share with you before you start chatting."),
            N(H, "android.widget.TextView", "[490,1615][653,1660]", text: "View note"),
            N(H, "android.widget.TextView", "[474,2006][607,2057]", text: "Cancel"));
        var device = new FakeDevice(d => d.Backs > 0 ? HingeMatches() : d.Taps.Count == 0 ? HingeMatches("Ana") : note);

        Assert.Equal(0, await Hinge(device).GreetAsync(10, NoPause, dryRun: false, CancellationToken.None));
        Assert.False(device.Typed);
        Assert.Equal((540, 2031), device.Taps[1]); // Cancel, not View note
    }

    [Fact]
    public void Hinge_reads_only_rows_marked_start_chat()
    {
        var screen = System.Xml.Linq.XDocument.Parse(HingeMatches("Ana", "Carla")).Root!;

        Assert.Equal(["Ana", "Carla"], HingeGreeter.NewMatches(screen).Select(m => m.Name));
    }

    [Fact]
    public async Task Hinge_respects_the_cap()
    {
        var device = new FakeDevice(d => HingeMatches("Ana", "Carla"));

        Assert.Equal(0, await Hinge(device).GreetAsync(0, NoPause, dryRun: false, CancellationToken.None));
        Assert.Empty(device.Taps);
    }
}
