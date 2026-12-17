using System.Text.RegularExpressions;
using System.Xml.Linq;
using MagicMatch.Core;
using Microsoft.Extensions.Logging;

namespace MagicMatch.Bumble;

/// <summary>
/// Sends the first message to new matches, like the Tinder bot does: Chats → "Your matches" row (matches with no
/// message yet) → open one → check it is that person's empty chat → type an opener → check the text → send → check it
/// went. Anything unexpected skips that match; a problem never stops the swiping that follows.
/// Bumble ended "Opening Moves" (December 2026): either person can now write first, and gets one message to start.
/// </summary>
public sealed partial class BumbleGreeter(
    IDevice device,
    Openers openers,
    ILogger logger,
    Func<TimeSpan, CancellationToken, Task>? delay = null,
    Random? random = null)
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    /// <summary>Greets up to <paramref name="max"/> new matches; returns how many were sent.</summary>
    public async Task<int> GreetAsync(int max, DelayRange pause, bool dryRun, CancellationToken ct)
    {
        if (openers.IsEmpty || max <= 0)
            return 0;

        var tried = new HashSet<string>(StringComparer.Ordinal);
        var sent = 0;

        if (!await OpenChatsAsync(ct))
        {
            logger.LogWarning("[BUMBLE] Could not open Chats: no messages this run.");
            return 0;
        }

        while (sent < max)
        {
            var list = Parse(await device.DumpAsync(ct));
            var next = NewMatches(list).FirstOrDefault(m => !tried.Contains(m.Name));
            if (next is null)
                break;
            tried.Add(next.Name);

            await device.TapAsync(next.Ring.CenterX, next.Ring.CenterY, ct);
            await _delay(TimeSpan.FromSeconds(3), ct);

            var result = await SendInChatAsync(next.Name, dryRun, ct);
            if (result == Outcome.Sent) sent++;

            await BackToChatsAsync(ct);
            if (result == Outcome.Sent)
                await _delay(TimeSpan.FromMilliseconds(pause.Next()), ct);
        }

        if (sent > 0 || tried.Count > 0)
            logger.LogInformation("[BUMBLE] Messages sent: {Sent} to {Tried} new match(es){DryRun}.", sent, tried.Count, dryRun ? " (dry run)" : "");
        return sent;
    }

    private enum Outcome { Sent, Skipped }

    private async Task<Outcome> SendInChatAsync(string name, bool dryRun, CancellationToken ct)
    {
        var chat = Parse(await device.DumpAsync(ct));
        for (var i = 0; i < 3 && !IsChatOf(chat, name); i++) // the chat may still be opening
        {
            await _delay(TimeSpan.FromSeconds(2), ct);
            chat = Parse(await device.DumpAsync(ct));
        }
        if (!IsChatOf(chat, name))
            return Skip(name, "the chat that opened is not theirs");
        if (Id(chat, "chatInput_text") is not { } input)
            return Skip(name, "no message box");
        if (!IsEmptyChat(chat))
            return Skip(name, "the chat already has messages");

        var message = openers.For(name, random);
        if (dryRun)
        {
            logger.LogInformation("[BUMBLE] Would message {Name}: {Message}", LogMask.Name(name), LogMask.Text(message, name));
            return Outcome.Skipped;
        }

        var box = Bounds.Parse(Attr(input, "bounds"));
        await device.TapAsync(box.CenterX, box.CenterY, ct);
        await _delay(TimeSpan.FromMilliseconds(800), ct);
        await device.ShellAsync(Openers.InputTextCommand(message), ct);
        await _delay(TimeSpan.FromMilliseconds(1200), ct);

        var typed = Parse(await device.DumpAsync(ct));
        if (Id(typed, "chatInput_text") is not { } filled || Attr(filled, "text").Trim() != message)
            return Skip(name, "the text in the box is not the opener");
        if (Id(typed, "chatInput_button_send") is not { } send)
            return Skip(name, "no send button");

        var button = Bounds.Parse(Attr(send, "bounds"));
        await device.TapAsync(button.CenterX, button.CenterY, ct);
        await _delay(TimeSpan.FromSeconds(3), ct);

        var after = Parse(await device.DumpAsync(ct));
        // Sent: the text now shows as a message bubble (or the box was emptied and the "one message to start" hint is gone;
        // Bumble may also hide the box until they reply).
        var bubble = after.Descendants("node").Any(n => Attr(n, "class") != "android.widget.EditText" && Attr(n, "text").Trim() == message);
        var boxCleared = Id(after, "chatInput_text") is not { } box2 || Attr(box2, "text").Trim() != message;
        var went = bubble || (boxCleared && !IsEmptyChat(after));
        if (!went)
            return Skip(name, "could not confirm the message went");

        logger.LogInformation("[BUMBLE] Messaged {Name}: {Message}", LogMask.Name(name), LogMask.Text(message, name));
        return Outcome.Sent;
    }

    private static bool IsChatOf(XElement chat, string name) =>
        Id(chat, "chatToolbar_title") is { } title && Attr(title, "text") == name;

    private Outcome Skip(string name, string why)
    {
        logger.LogWarning("[BUMBLE] Not messaging {Name}: {Why}.", LogMask.Name(name), why);
        return Outcome.Skipped;
    }

    /// <summary>Gets to the Chats tab from wherever the app is (a chat, the deck, a profile).</summary>
    private async Task<bool> OpenChatsAsync(CancellationToken ct)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var screen = Parse(await device.DumpAsync(ct));
            if (Package(screen) != BumbleScreen.Package)
            {
                await device.ShellAsync($"monkey -p {BumbleScreen.Package} -c android.intent.category.LAUNCHER 1", ct);
                await _delay(TimeSpan.FromSeconds(8), ct);
                continue;
            }
            if (Id(screen, "connections_connectionsTitleValue") is not null || Id(screen, "connections_expiringConnectionsTitle") is not null)
                return true;
            if (TabBar(screen)?.Descendants("node").FirstOrDefault(n => Attr(n, "content-desc") == "Chats") is { } tab)
            {
                var b = Bounds.Parse(Attr(tab, "bounds"));
                await device.TapAsync(b.CenterX, b.CenterY, ct);
                await _delay(TimeSpan.FromSeconds(3), ct);
                continue;
            }
            await device.BackAsync(ct); // a chat or a profile: back out to the tabs
            await _delay(TimeSpan.FromSeconds(2), ct);
        }
        return false;
    }

    private async Task BackToChatsAsync(CancellationToken ct)
    {
        await device.BackAsync(ct);
        await _delay(TimeSpan.FromSeconds(2), ct);
        await OpenChatsAsync(ct);
    }

    public sealed record NewMatch(string Name, Bounds Ring);

    /// <summary>The "Your matches" row: matches nobody has written to yet (above the "Chats" list).</summary>
    public static IReadOnlyList<NewMatch> NewMatches(XElement screen)
    {
        var chatsTitle = Id(screen, "connections_connectionsTitleValue");
        var limit = chatsTitle is null ? int.MaxValue : Bounds.Parse(Attr(chatsTitle, "bounds")).Top;
        return screen.Descendants("node")
            .Where(n => Attr(n, "resource-id").EndsWith(":id/connectionItem_ringView", StringComparison.Ordinal))
            .Select(n => (Node: n, Match: RingLabel().Match(Attr(n, "content-desc")), Bounds: Bounds.Parse(Attr(n, "bounds"))))
            .Where(r => r.Match.Success && r.Bounds.Bottom <= limit && r.Bounds.CenterX < 1080)
            .Select(r => new NewMatch(r.Match.Groups["name"].Value.Trim(), r.Bounds))
            .ToList();
    }

    /// <summary>A chat nobody wrote in yet: Bumble shows its "one message to start" hint or expiry timer.</summary>
    private static bool IsEmptyChat(XElement screen) =>
        screen.Descendants("node").Any(n =>
            Attr(n, "resource-id").Contains(":id/chatEmpty", StringComparison.Ordinal) ||
            Attr(n, "text").StartsWith("You get one message to start", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"^(?<name>[^,]+),.*\bmatch$")]
    private static partial Regex RingLabel();

    private static XElement Parse(string xml) => XDocument.Parse(xml).Root ?? throw new FormatException("Empty UI dump.");
    private static XElement? TabBar(XElement screen) => Id(screen, "mainApp_navigationTabBar");
    private static string? Package(XElement screen) => screen.Descendants("node").Select(n => Attr(n, "package")).FirstOrDefault(p => p.Length > 0);
    private static XElement? Id(XElement screen, string id) =>
        screen.Descendants("node").FirstOrDefault(n => Attr(n, "resource-id").EndsWith(":id/" + id, StringComparison.Ordinal));
    private static string Attr(XElement n, string name) => (string?)n.Attribute(name) ?? "";
}
