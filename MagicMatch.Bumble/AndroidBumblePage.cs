using MagicMatch.Core;
using Microsoft.Extensions.Logging;

namespace MagicMatch.Bumble;

/// <summary>
/// The Bumble Android app on an emulator, driven like a person would: it reads the card on screen by scrolling
/// through it, and votes with the card's own "Like" / "Not for me" buttons. It never talks to Bumble's servers
/// itself. Anything it does not recognize (a verification, a paywall, a new dialog) stops the run with a screenshot.
/// </summary>
public sealed class AndroidBumblePage(
    BumbleOptions options,
    IDevice device,
    ILogger logger,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : IBumblePage
{
    /// <summary>A scroll of this many pixels moves the card about <see cref="ExpectedShift"/> (touch slop eats the rest). Kept short on purpose: frames must overlap by more than the tallest photo so they share an edge to line up on.</summary>
    private const int ScrollPixels = 600;
    private const int ExpectedShift = 585;
    private const int MaxFramesPerCard = 30;
    private const int EmptyDeckChecks = 3;
    private const int MaxRestartsPerRun = 3;
    private const int MaxBlindBacksPerCard = 2;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private int _restarts;
    private int _blindBacks;
    private bool _emptyRecorded;
    private CardReading? _reading;
    private BumbleProfile? _current;

    public int Matches { get; private set; }

    /// <summary>Wakes the screen, brings Bumble to the front and opens the People deck.</summary>
    public async Task OpenAsync(CancellationToken ct)
    {
        await device.ShellAsync("input keyevent KEYCODE_WAKEUP", ct);

        for (var attempt = 0; attempt < 6; attempt++)
        {
            var screen = BumbleScreen.Parse(await device.DumpAsync(ct));
            if (screen.ForegroundPackage != BumbleScreen.Package)
            {
                logger.LogInformation("[BUMBLE] Opening the app...");
                await device.ShellAsync($"monkey -p {BumbleScreen.Package} -c android.intent.category.LAUNCHER 1", ct);
                await _delay(TimeSpan.FromSeconds(8), ct);
                continue;
            }

            if (screen.OnDeck && screen.Dialog is null)
                return;

            if (await ClearAsync(screen, afterVote: false, ct) is not null)
                continue;

            if (screen.Dialog is null && screen.PeopleTab is { } tab)
            {
                await device.TapAsync(tab.CenterX, tab.CenterY, ct);
                await _delay(TimeSpan.FromSeconds(3), ct);
                continue;
            }

            await SettleAsync(screen, ct);
        }

        await StopAsync("Could not get to the People deck.", ct);
    }

    public async Task<BumbleProfile?> CurrentAsync(CancellationToken ct)
    {
        var screen = await ReadAsync(ct);
        if (screen.Slots.Count == 0)
            screen = await WaitForCardsAsync(screen, ct);
        if (screen.Slots.Count == 0)
        {
            await RecordEmptyDeckAsync(screen, ct);
            return null;
        }

        // A card left half-read (e.g. an earlier run stopped): scroll it back to its top first.
        for (var i = 0; screen.Slots.FirstOrDefault(s => !s.AtTop) is { } scrolled; i++)
        {
            if (i >= 15)
                await StopAsync("Could not scroll the card back to its top.", ct);
            await device.DragAsync(scrolled.List.CenterX, scrolled.List.Top + 300, scrolled.List.CenterX, scrolled.List.Bottom - 100, ct);
            screen = await ReadAsync(ct);
        }

        // The deck has two card views and the dump does not say which is on top (their order even flips
        // between dumps). Only the top card scrolls, and the one beneath always sits at its top: so the card
        // being read is, in every frame, the one slot that is not at its top.
        var first = screen;
        var reading = new CardReading();
        var stuck = 0;
        while (reading.Frames < MaxFramesPerCard && stuck < 2)
        {
            await ScrollAsync(first.Slots[0].List, up: true, ct);
            screen = await ReadAsync(ct);
            var moved = screen.Slots.Where(s => !s.AtTop).ToList();
            if (moved.Count == 0 && reading.Frames == 0 && _blindBacks < MaxBlindBacksPerCard)
            {
                // Nothing moved: some feature intros ("Stand out before you match, with Compliments") cover the deck
                // without showing up in the dump, which still shows the cards beneath. Back closes them.
                _blindBacks++;
                logger.LogInformation("[BUMBLE] The card did not scroll: pressing Back in case a screen is covering it.");
                await device.BackAsync(ct);
                await _delay(TimeSpan.FromMilliseconds(1500), ct);
                await OpenAsync(ct);
                return await CurrentAsync(ct);
            }
            if (moved.Count != 1)
                await StopAsync($"Could not tell which card is on top ({moved.Count} cards scrolled).", ct);
            var top = moved[0];

            if (reading.Frames == 0)
            {
                var key = MainPhoto(top);
                var start = first.Slots.FirstOrDefault(s => key is not null && MainPhoto(s) == key);
                if (start is null)
                    await StopAsync("Could not match the card before and after the first scroll.", ct);
                reading.Add(start!);
            }

            var offset = reading.Offset;
            reading.Add(top, ExpectedShift);
            if (reading.ReachedEnd) break;
            stuck = reading.Offset == offset ? stuck + 1 : 0;
        }

        _blindBacks = 0;
        _reading = reading;
        _current = reading.ToProfile();
        return _current;
    }

    /// <summary>
    /// An empty deck is not always the end: the app sometimes hangs on its loading logo with no cards (and no
    /// filter button) until it is reopened. So wait a moment for cards, then restart the app (a few times per run at most)
    /// and look again before calling the deck empty.
    /// </summary>
    private async Task<BumbleScreen> WaitForCardsAsync(BumbleScreen screen, CancellationToken ct)
    {
        while (true)
        {
            for (var i = 0; i < EmptyDeckChecks && screen.Slots.Count == 0; i++)
            {
                await _delay(TimeSpan.FromSeconds(3), ct);
                screen = await ReadAsync(ct);
            }

            if (screen.Slots.Count > 0 || _restarts >= MaxRestartsPerRun)
                return screen;

            _restarts++;
            logger.LogInformation("[BUMBLE] The deck looks empty: restarting the app in case it is stuck loading.");
            await device.ShellAsync($"am force-stop {BumbleScreen.Package}", ct);
            await _delay(TimeSpan.FromSeconds(2), ct);
            await OpenAsync(ct);
            screen = await ReadAsync(ct);
        }
    }

    /// <summary>
    /// Leaves evidence of what an "empty" deck looked like (its texts in the log, and a screenshot), so a real
    /// "you've seen everyone" can be told apart from a screen the bot does not know. Once per run.
    /// </summary>
    private async Task RecordEmptyDeckAsync(BumbleScreen screen, CancellationToken ct)
    {
        if (_emptyRecorded) return;
        _emptyRecorded = true;
        logger.LogInformation("[BUMBLE] Empty deck. Screen says: {Texts}",
            screen.Texts.Count == 0 ? "(nothing)" : string.Join(" | ", screen.Texts.Take(12)));
        if (string.IsNullOrEmpty(options.ScreenshotDir)) return;
        try
        {
            Directory.CreateDirectory(options.ScreenshotDir);
            var path = Path.Combine(options.ScreenshotDir, $"bumble-empty-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            await device.ScreenshotAsync(path, ct);
            logger.LogInformation("[BUMBLE] Screenshot: {Path}", path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not save a screenshot: {Error}", ex.Message);
        }
    }

    /// <summary>The main photo's description ("Ana’s main photo"), which tells the two cards apart.</summary>
    private static string? MainPhoto(CardSlot slot) =>
        slot.Section("summaryContainer")?.Texts.FirstOrDefault(t => t.EndsWith("main photo", StringComparison.Ordinal));

    public async Task<BumbleVote?> VoteAsync(bool like, CancellationToken ct)
    {
        var frame = _reading?.Last;
        var label = like ? "Like" : "Not for me";
        if (_current is null || frame?.Section("votingContainer") is not { } voting ||
            !voting.Buttons.TryGetValue(label, out var button) || button.Bottom > frame.List.Bottom)
            return null;

        await device.TapAsync(button.CenterX, button.CenterY, ct);
        await _delay(TimeSpan.FromMilliseconds(1500), ct);

        var screen = await ReadAsync(ct, afterVote: true);
        if (screen.Slots.Any(s => s.Fingerprint == frame.Fingerprint))
            return null; // the card is still there: the tap did not vote

        var vote = new BumbleVote(_current.Id, like);
        _reading = null;
        _current = null;
        return vote;
    }

    /// <summary>Dumps the screen and clears what can safely be cleared; stops on anything else.</summary>
    private async Task<BumbleScreen> ReadAsync(CancellationToken ct, bool afterVote = false)
    {
        var screen = BumbleScreen.Parse(await device.DumpAsync(ct));
        for (var i = 0; i < 4; i++)
        {
            var next = await ClearAsync(screen, afterVote, ct);
            if (next is null) return screen;
            screen = next;
        }
        return await SettleAsync(screen, ct);
    }

    /// <summary>Handles one known interruption and returns the new screen, or null when there is nothing to clear.</summary>
    private async Task<BumbleScreen?> ClearAsync(BumbleScreen screen, bool afterVote, CancellationToken ct)
    {
        if (screen.ForegroundPackage != BumbleScreen.Package)
            return null;

        // First-swipe confirmations ("Not interested? Swiping a profile to the left means...").
        if (screen.Dialog is { } dialog && IsSwipeConfirmation(dialog) &&
            dialog.Buttons.FirstOrDefault(b => !b.Key.Equals("CANCEL", StringComparison.OrdinalIgnoreCase)) is { Key: not null } confirm)
        {
            logger.LogInformation("[BUMBLE] Confirming \"{Title}\".", dialog.Title);
            await device.TapAsync(confirm.Value.CenterX, confirm.Value.CenterY, ct);
            await _delay(TimeSpan.FromMilliseconds(1200), ct);
            return BumbleScreen.Parse(await device.DumpAsync(ct));
        }

        // A match screen after a like: count it and go back to the deck (Bumble: she writes first).
        if (afterVote && !screen.OnDeck && screen.Dialog is null &&
            screen.Texts.Any(t => t.Contains("match", StringComparison.OrdinalIgnoreCase)))
        {
            Matches++;
            logger.LogInformation("[BUMBLE] It's a match!");
            await device.BackAsync(ct);
            await _delay(TimeSpan.FromMilliseconds(1500), ct);
            return BumbleScreen.Parse(await device.DumpAsync(ct));
        }

        // "Enjoying Bumble? We'd love your feedback. Yes / No": answer No (its hidden "Close" does nothing).
        if (screen.FeedbackNo is { } no)
        {
            logger.LogInformation("[BUMBLE] Dismissing \"Enjoying Bumble?\" (No).");
            await device.TapAsync(no.CenterX, no.CenterY, ct);
            await _delay(TimeSpan.FromMilliseconds(1500), ct);
            return BumbleScreen.Parse(await device.DumpAsync(ct));
        }

        // A full-screen feature intro or promo over the deck ("Like them? Say it with a reaction"): close it with
        // its X. Only the X: never "Get started", "Upgrade" or anything else it offers.
        if (!screen.OnDeck && screen.Dialog is null && screen.CloseButton is { } close)
        {
            logger.LogInformation("[BUMBLE] Closing \"{Title}\".", screen.Texts.FirstOrDefault() ?? "a screen over the deck");
            await device.TapAsync(close.CenterX, close.CenterY, ct);
            await _delay(TimeSpan.FromMilliseconds(1500), ct);
            return BumbleScreen.Parse(await device.DumpAsync(ct));
        }

        return null;
    }

    private static bool IsSwipeConfirmation(ScreenDialog d) =>
        (d.Title ?? "").Contains("interested", StringComparison.OrdinalIgnoreCase) ||
        (d.Message ?? "").StartsWith("Swiping a profile", StringComparison.OrdinalIgnoreCase);

    /// <summary>The screen must be the deck with no dialog; otherwise stop (with a screenshot).</summary>
    private async Task<BumbleScreen> SettleAsync(BumbleScreen screen, CancellationToken ct)
    {
        if (screen.ForegroundPackage != BumbleScreen.Package)
            await StopAsync($"Bumble is not on screen ({screen.ForegroundPackage ?? "nothing"}).", ct);
        if (screen.Dialog is { } d)
            await StopAsync($"Unexpected dialog: \"{d.Title}\" {d.Message} [{string.Join(", ", d.Buttons.Keys)}]", ct);
        if (!screen.OnDeck)
            await StopAsync($"Not on the People deck. Screen says: {string.Join(" | ", screen.Texts.Take(8))}", ct);
        return screen;
    }

    private Task ScrollAsync(Bounds list, bool up, CancellationToken ct)
    {
        var low = list.Bottom - 450;
        var high = low - ScrollPixels;
        return up
            ? device.DragAsync(list.CenterX, low, list.CenterX, high, ct)
            : device.DragAsync(list.CenterX, high, list.CenterX, low, ct);
    }

    private async Task StopAsync(string reason, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(options.ScreenshotDir))
        {
            try
            {
                Directory.CreateDirectory(options.ScreenshotDir);
                var path = Path.Combine(options.ScreenshotDir, $"bumble-stop-{DateTime.Now:yyyyMMdd-HHmmss}.png");
                await device.ScreenshotAsync(path, ct);
                reason += $" Screenshot: {path}";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Could not save a screenshot: {Error}", ex.Message);
            }
        }
        throw new BumbleStopException(reason);
    }
}
