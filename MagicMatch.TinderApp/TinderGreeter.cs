using System.Xml.Linq;
using MagicMatch.Core;
using Microsoft.Extensions.Logging;

namespace MagicMatch.TinderApp;

/// <summary>
/// Sends the first message to new matches: Chat tab → a tile in "New Matches" → check it is that person's chat and
/// nobody wrote yet ("You matched with …" and no messages) → type an opener → check the text → send → check it shows.
/// Anything unexpected skips that match; a problem never stops the swiping that follows.
/// </summary>
public sealed class TinderGreeter(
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

        if (!await OpenChatAsync(ct))
        {
            logger.LogWarning("[TINDER] Could not open the Chat tab: no messages this run.");
            return 0;
        }

        var tried = new HashSet<string>(StringComparer.Ordinal);
        var sent = 0;
        var scrolls = 0;
        while (sent < max)
        {
            var screen = Parse(await device.DumpAsync(ct));
            var next = NewMatches(screen).FirstOrDefault(m => !tried.Contains(m.Name));
            if (next is null)
            {
                var row = Nodes(screen).FirstOrDefault(n => Id(n) == "newMatchesRecyclerView");
                if (row is null || scrolls++ >= MaxScrolls)
                    break;
                var b = Bounds.Parse(Attr(row, "bounds"));
                if (b.Right < 600) break; // the row holds only the "Likes" tile: no new matches
                await device.DragAsync(b.Right - 60, b.CenterY, 120, b.CenterY, ct); // further along the row
                await _delay(TimeSpan.FromSeconds(2), ct);
                continue;
            }
            tried.Add(next.Name);

            await device.TapAsync(next.Tile.CenterX, next.Tile.CenterY, ct);
            await _delay(TimeSpan.FromSeconds(3), ct);

            var result = await SendInChatAsync(next.Name, dryRun, ct);
            if (result) sent++;

            await BackToChatAsync(ct);
            if (result)
                await _delay(TimeSpan.FromMilliseconds(pause.Next()), ct);
        }

        if (tried.Count == 0)
            logger.LogInformation("[TINDER] No new matches to message.");
        else
            logger.LogInformation("[TINDER] Messages sent: {Sent} to {Tried} new match(es){DryRun}.", sent, tried.Count, dryRun ? " (dry run)" : "");
        return sent;
    }

    private async Task<bool> SendInChatAsync(string name, bool dryRun, CancellationToken ct)
    {
        var chat = Parse(await device.DumpAsync(ct));
        for (var i = 0; i < 3 && !IsChatOf(chat, name); i++) // the chat may still be opening
        {
            await _delay(TimeSpan.FromSeconds(2), ct);
            chat = Parse(await device.DumpAsync(ct));
        }
        if (!IsChatOf(chat, name))
            return Skip(name, "the chat that opened is not theirs");
        if (Nodes(chat).Any(n => Id(n) is "chatTextMessageContent" or "chatTextMessageEmojiContent"))
            return Skip(name, "the chat already has messages");
        if (!Nodes(chat).Any(n => Attr(n, "text").StartsWith("You matched with", StringComparison.OrdinalIgnoreCase)))
            return Skip(name, "not a fresh match");
        if (Nodes(chat).FirstOrDefault(n => Id(n) is "textMessageInput" or "textMessageInputHintOverlay") is not { } input)
            return Skip(name, "no message box");

        var message = openers.For(name, random);
        if (dryRun)
        {
            logger.LogInformation("[TINDER] Would message {Name}: {Message}", LogMask.Name(name), LogMask.Text(message, name));
            return false;
        }

        if (!await TypeAsync(message, Bounds.Parse(Attr(input, "bounds")), ct))
        {
            await ClearDraftAsync(message.Length, ct);
            return Skip(name, "the text in the box is not the opener");
        }
        if (Nodes(Parse(await device.DumpAsync(ct))).FirstOrDefault(n => Id(n) == "textMessageSendButton") is not { } send)
        {
            await ClearDraftAsync(message.Length, ct);
            return Skip(name, "no send button");
        }

        var button = Bounds.Parse(Attr(send, "bounds"));
        await device.TapAsync(button.CenterX, button.CenterY, ct);
        await _delay(TimeSpan.FromSeconds(3), ct);

        var after = Parse(await device.DumpAsync(ct));
        if (!Nodes(after).Any(n => Id(n) == "chatTextMessageContent" && Attr(n, "text").Trim() == message))
            return Skip(name, "could not confirm the message went");

        logger.LogInformation("[TINDER] Messaged {Name}: {Message}", LogMask.Name(name), LogMask.Text(message, name));
        return true;
    }

    /// <summary>
    /// Types the message and checks the box holds exactly that. In an empty chat the first letter makes the Send button
    /// appear and the focus jump to her photo, and the next space would "click" it and open her profile. So the first
    /// letter goes alone, then the box is tapped again and must have the focus before the rest is typed.
    /// </summary>
    private async Task<bool> TypeAsync(string message, Bounds box, CancellationToken ct)
    {
        await device.TapAsync(box.CenterX, box.CenterY, ct);
        await _delay(TimeSpan.FromSeconds(1), ct);
        if (await InputAsync(ct) is not { } empty || !IsFocused(empty) || Attr(empty, "text").Length > 0)
            return false;

        await device.ShellAsync(Openers.InputTextCommand(message[..1]), ct);
        await _delay(TimeSpan.FromSeconds(1), ct);
        if (await InputAsync(ct) is not { } started || Attr(started, "text") != message[..1])
            return false;
        if (!IsFocused(started))
        {
            var b = Bounds.Parse(Attr(started, "bounds"));
            await device.TapAsync(b.CenterX, b.CenterY, ct); // right of the letter: the cursor goes after it
            await _delay(TimeSpan.FromSeconds(1), ct);
            if (await InputAsync(ct) is not { } again || !IsFocused(again))
                return false;
        }

        if (message.Length > 1)
            await device.ShellAsync(Openers.InputTextCommand(message[1..]), ct);
        await _delay(TimeSpan.FromMilliseconds(1200), ct);
        return await InputAsync(ct) is { } filled && Attr(filled, "text").Trim() == message;
    }

    /// <summary>Removes a half-typed opener, so it is not in the way next time. Only while the box has the focus.</summary>
    private async Task ClearDraftAsync(int length, CancellationToken ct)
    {
        if (await InputAsync(ct) is not { } input || Attr(input, "text").Length == 0)
            return;
        var b = Bounds.Parse(Attr(input, "bounds"));
        await device.TapAsync(b.CenterX, b.CenterY, ct);
        await _delay(TimeSpan.FromSeconds(1), ct);
        if (await InputAsync(ct) is not { } focused || !IsFocused(focused))
            return;
        await device.ShellAsync("input keyevent KEYCODE_MOVE_END " + string.Join(' ', Enumerable.Repeat("KEYCODE_DEL", length + 1)), ct);
    }

    private async Task<XElement?> InputAsync(CancellationToken ct) =>
        Nodes(Parse(await device.DumpAsync(ct))).FirstOrDefault(n => Id(n) == "textMessageInput");

    private static bool IsFocused(XElement n) => Attr(n, "focused") == "true";

    private static bool IsChatOf(XElement chat, string name) =>
        Nodes(chat).Any(n => Id(n) == "textViewName" && Attr(n, "text").Trim() == name);

    private bool Skip(string name, string why)
    {
        logger.LogWarning("[TINDER] Not messaging {Name}: {Why}.", LogMask.Name(name), why);
        return false;
    }

    /// <summary>Gets to the Chat tab from wherever the app is (a chat, the deck, a profile).</summary>
    private async Task<bool> OpenChatAsync(CancellationToken ct)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var screen = Parse(await device.DumpAsync(ct));
            var nodes = Nodes(screen).ToList();
            if (nodes.Select(n => Attr(n, "package")).FirstOrDefault(p => p.Length > 0) != TinderScreen.Package)
            {
                await device.ShellAsync($"monkey -p {TinderScreen.Package} -c android.intent.category.LAUNCHER 1", ct);
                await _delay(TimeSpan.FromSeconds(8), ct);
                continue;
            }
            if (nodes.Any(n => Id(n) == "navigation_bar_item_large_label_view" && Attr(n, "text") == "Chat"))
                return true;
            if (nodes.FirstOrDefault(n => Id(n) == "navigationView" && Attr(n, "content-desc") == "Exit chat") is { } exit)
            {
                var e = Bounds.Parse(Attr(exit, "bounds"));
                await device.TapAsync(e.CenterX, e.CenterY, ct);
                await _delay(TimeSpan.FromSeconds(2), ct);
                continue;
            }
            if (nodes.FirstOrDefault(n => Id(n) == "action_matches") is { } tab)
            {
                var b = Bounds.Parse(Attr(tab, "bounds"));
                await device.TapAsync(b.CenterX, b.CenterY, ct);
                await _delay(TimeSpan.FromSeconds(3), ct);
                continue;
            }
            await device.BackAsync(ct);
            await _delay(TimeSpan.FromSeconds(2), ct);
        }
        return false;
    }

    private async Task BackToChatAsync(CancellationToken ct)
    {
        var screen = Parse(await device.DumpAsync(ct));
        if (Nodes(screen).FirstOrDefault(n => Id(n) == "navigationView" && Attr(n, "content-desc") == "Exit chat") is { } exit)
        {
            var e = Bounds.Parse(Attr(exit, "bounds"));
            await device.TapAsync(e.CenterX, e.CenterY, ct);
        }
        else
        {
            await device.BackAsync(ct);
        }
        await _delay(TimeSpan.FromSeconds(2), ct);
        await OpenChatAsync(ct);
    }

    public sealed record NewMatch(string Name, Bounds Tile);

    /// <summary>Tiles in the "New Matches" row, except the "Likes" one: matches nobody has written to yet.</summary>
    public static IReadOnlyList<NewMatch> NewMatches(XElement screen)
    {
        var result = new List<NewMatch>();
        // The row's "Likes" tile is a newMatchRowContainer; the matches are newMatchAvatarAndNameContainer.
        foreach (var tile in Nodes(screen).Where(n => Id(n) is "newMatchAvatarAndNameContainer" or "newMatchRowContainer"))
        {
            var inner = tile.Descendants("node").ToList();
            if (inner.Any(n => Id(n) is "fastMatchLikesCountContainer" or "fastMatchLikesCount"))
                continue;
            var name = inner.Select(n => Attr(n, "text").Trim()).FirstOrDefault(t => t.Length > 0);
            var b = Bounds.Parse(Attr(tile, "bounds"));
            if (name is not null && b.Right - b.Left > 100) // fully on screen, not a sliver at the edge
                result.Add(new NewMatch(name, b));
        }
        return result;
    }

    private static IEnumerable<XElement> Nodes(XElement screen) => screen.Descendants("node");
    private static XElement Parse(string xml) => XDocument.Parse(xml).Root ?? throw new FormatException("Empty UI dump.");
    private static string Attr(XElement n, string name) => (string?)n.Attribute(name) ?? "";

    private static string Id(XElement n)
    {
        var id = Attr(n, "resource-id");
        var slash = id.IndexOf(":id/", StringComparison.Ordinal);
        return slash >= 0 ? id[(slash + 4)..] : id;
    }
}
