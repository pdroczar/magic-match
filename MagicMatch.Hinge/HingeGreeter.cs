using System.Xml.Linq;
using MagicMatch.Core;
using Microsoft.Extensions.Logging;

namespace MagicMatch.Hinge;

/// <summary>
/// Sends the first message to new matches, like the Tinder bot does: Matches tab → a row marked "Start chat" →
/// check it is that person's chat and nobody wrote yet ("Start the chat with …") → type an opener → check the text →
/// send → check it shows as sent. Anything unexpected skips that match; a problem never stops the liking that follows.
/// </summary>
public sealed class HingeGreeter(
    IDevice device,
    Openers openers,
    ILogger logger,
    Func<TimeSpan, CancellationToken, Task>? delay = null,
    Random? random = null)
{
    private const int MaxScrolls = 3;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    /// <summary>Greets up to <paramref name="max"/> new matches; returns how many were sent.</summary>
    public async Task<int> GreetAsync(int max, DelayRange pause, bool dryRun, CancellationToken ct)
    {
        if (openers.IsEmpty || max <= 0)
            return 0;

        if (!await OpenMatchesAsync(ct))
        {
            logger.LogWarning("[HINGE] Could not open Matches: no messages this run.");
            return 0;
        }

        var tried = new HashSet<string>(StringComparer.Ordinal);
        var sent = 0;
        var scrolls = 0;
        while (sent < max)
        {
            var list = Parse(await device.DumpAsync(ct));
            var next = NewMatches(list).FirstOrDefault(m => !tried.Contains(m.Name));
            if (next is null)
            {
                if (scrolls++ >= MaxScrolls)
                    break;
                await device.DragAsync(540, 1900, 540, 900, ct); // look further down the list
                await _delay(TimeSpan.FromSeconds(2), ct);
                continue;
            }
            tried.Add(next.Name);

            await device.TapAsync(540, next.Row.CenterY, ct); // the middle of the row
            await _delay(TimeSpan.FromSeconds(3), ct);

            var result = await SendInChatAsync(next.Name, dryRun, ct);
            if (result) sent++;

            await BackToMatchesAsync(ct);
            if (result)
                await _delay(TimeSpan.FromMilliseconds(pause.Next()), ct);
        }

        if (tried.Count > 0)
            logger.LogInformation("[HINGE] Messages sent: {Sent} to {Tried} new match(es){DryRun}.", sent, tried.Count, dryRun ? " (dry run)" : "");
        return sent;
    }

    private async Task<bool> SendInChatAsync(string name, bool dryRun, CancellationToken ct)
    {
        var chat = Parse(await device.DumpAsync(ct));
        for (var i = 0; i < 3 && !IsChatOf(chat, name) && NoteCancel(chat) is null; i++) // the chat may still be opening
        {
            await _delay(TimeSpan.FromSeconds(2), ct);
            chat = Parse(await device.DumpAsync(ct));
        }
        if (NoteCancel(chat) is { } cancel)
        {
            // "{name} has something to share with you before you start chatting": her note often asks something
            // (kids, long distance), so a canned opener would not fit. Leave it for a personal reply.
            var b = Bounds.Parse(Attr(cancel, "bounds"));
            await device.TapAsync(b.CenterX, b.CenterY, ct);
            await _delay(TimeSpan.FromSeconds(1), ct);
            return Skip(name, "she left a note, so it needs a personal reply");
        }
        if (!IsChatOf(chat, name))
            return Skip(name, "the chat that opened is not theirs");
        if (!Nodes(chat).Any(n => Attr(n, "text").Trim().Equals($"Start the chat with {name}", StringComparison.OrdinalIgnoreCase)))
            return Skip(name, "the chat already has messages");
        if (Nodes(chat).FirstOrDefault(n => Attr(n, "class") == "android.widget.EditText") is not { } input)
            return Skip(name, "no message box");

        var message = openers.For(name, random);
        if (dryRun)
        {
            logger.LogInformation("[HINGE] Would message {Name}: {Message}", LogMask.Name(name), LogMask.Text(message, name));
            return false;
        }

        var box = Bounds.Parse(Attr(input, "bounds"));
        await device.TapAsync(box.CenterX, box.CenterY, ct);
        await _delay(TimeSpan.FromMilliseconds(800), ct);
        await device.ShellAsync(Openers.InputTextCommand(message), ct);
        await _delay(TimeSpan.FromMilliseconds(1200), ct);

        var typed = Parse(await device.DumpAsync(ct));
        if (Nodes(typed).FirstOrDefault(n => Attr(n, "class") == "android.widget.EditText") is not { } filled || Attr(filled, "text").Trim() != message)
            return Skip(name, "the text in the box is not the opener");
        if (Nodes(typed).FirstOrDefault(n => Attr(n, "content-desc") == "Send message") is not { } send)
            return Skip(name, "no send button");

        var button = Bounds.Parse(Attr(send, "bounds"));
        await device.TapAsync(button.CenterX, button.CenterY, ct);
        await _delay(TimeSpan.FromSeconds(3), ct);

        // Sent: Hinge shows it as " You: <text>. " and the "Start the chat" line goes away.
        var after = Parse(await device.DumpAsync(ct));
        var shown = Nodes(after).Any(n => Attr(n, "content-desc").Contains("You: " + message, StringComparison.Ordinal));
        var started = !Nodes(after).Any(n => Attr(n, "text").StartsWith("Start the chat with", StringComparison.OrdinalIgnoreCase));
        if (!shown && !started)
            return Skip(name, "could not confirm the message went");

        logger.LogInformation("[HINGE] Messaged {Name}: {Message}", LogMask.Name(name), LogMask.Text(message, name));
        return true;
    }

    // Hinge sometimes keeps a trailing space on names ("Sunita "), in the header and in "Start the chat with …".
    private static bool IsChatOf(XElement chat, string name) =>
        Nodes(chat).Any(n => Attr(n, "text").Trim() == name && Bounds.Parse(Attr(n, "bounds")).Top < 300);

    /// <summary>The Cancel button of the sheet Hinge shows before the chat when the match left a note.</summary>
    private static XElement? NoteCancel(XElement screen) =>
        Nodes(screen).Any(n => Attr(n, "text").Contains("has something to share with you", StringComparison.OrdinalIgnoreCase))
            ? Nodes(screen).FirstOrDefault(n => Attr(n, "text") == "Cancel")
            : null;

    private bool Skip(string name, string why)
    {
        logger.LogWarning("[HINGE] Not messaging {Name}: {Why}.", LogMask.Name(name), why);
        return false;
    }

    /// <summary>Gets to the Matches tab from wherever the app is (a chat, Discover, a profile).</summary>
    private async Task<bool> OpenMatchesAsync(CancellationToken ct)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var screen = Parse(await device.DumpAsync(ct));
            if (Nodes(screen).Select(n => Attr(n, "package")).FirstOrDefault(p => p.Length > 0) != HingeScreen.Package)
            {
                await device.ShellAsync($"monkey -p {HingeScreen.Package} -c android.intent.category.LAUNCHER 1", ct);
                await _delay(TimeSpan.FromSeconds(8), ct);
                continue;
            }
            if (Nodes(screen).Any(n => Attr(n, "text") == "Matches" && Bounds.Parse(Attr(n, "bounds")).Top < 500))
                return true; // the Matches page title
            if (Nodes(screen).FirstOrDefault(n => Attr(n, "content-desc").StartsWith("Matches", StringComparison.Ordinal)) is { } tab)
            {
                var b = Bounds.Parse(Attr(tab, "bounds"));
                await device.TapAsync(b.CenterX, b.CenterY, ct);
                await _delay(TimeSpan.FromSeconds(3), ct);
                continue;
            }
            await device.BackAsync(ct); // a chat, a profile or a sheet: back out to the tabs
            await _delay(TimeSpan.FromSeconds(2), ct);
        }
        return false;
    }

    private async Task BackToMatchesAsync(CancellationToken ct)
    {
        await device.BackAsync(ct);
        await _delay(TimeSpan.FromSeconds(2), ct);
        await OpenMatchesAsync(ct);
    }

    public sealed record NewMatch(string Name, Bounds Row);

    /// <summary>Rows marked "Start chat": matches nobody has written to yet. The name is the row's first text.</summary>
    public static IReadOnlyList<NewMatch> NewMatches(XElement screen)
    {
        var nodes = Nodes(screen).ToList();
        var result = new List<NewMatch>();
        foreach (var badge in nodes.Where(n => Attr(n, "content-desc") == "Start chat Badge"))
        {
            var b = Bounds.Parse(Attr(badge, "bounds"));
            var name = nodes
                .Where(n => Attr(n, "class") == "android.widget.TextView" && Attr(n, "text").Length > 0)
                .Select(n => (Node: n, Bounds: Bounds.Parse(Attr(n, "bounds"))))
                .Where(t => t.Bounds.Right <= b.Left && Math.Abs(t.Bounds.CenterY - b.CenterY) <= 40)
                .OrderBy(t => t.Bounds.Left)
                .FirstOrDefault();
            if (name.Node is not null && b.Bottom < 2170) // above the tab bar
                result.Add(new NewMatch(Attr(name.Node, "text").Trim(), name.Bounds));
        }
        return result;
    }

    private static IEnumerable<XElement> Nodes(XElement screen) => screen.Descendants("node");
    private static XElement Parse(string xml) => XDocument.Parse(xml).Root ?? throw new FormatException("Empty UI dump.");
    private static string Attr(XElement n, string name) => (string?)n.Attribute(name) ?? "";
}
