using System.Diagnostics;
using MagicMatch.Core;
using Microsoft.Extensions.Logging;

namespace MagicMatch.TinderApp;

/// <summary>
/// The Tinder Android app on an emulator, driven like a person would: it reads the card on top of the deck, opens the
/// full profile and scrolls it to the end (for the bio filter), and votes with the profile's own Like / Pass buttons.
/// It never talks to Tinder's servers itself. Anything it does not recognize stops the run with a screenshot.
/// It never taps Boost, Super Like, First Impression or anything else that costs.
/// </summary>
public sealed class AndroidTinderPage(
    TinderAppOptions options,
    IDevice device,
    ILogger logger,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : ITinderPage
{
    private const int MaxProfileScrolls = 8;
    private const int EmptyDeckChecks = 3;
    private const int MaxRestartsPerRun = 2;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private static readonly string[] PaidWords = ["Boost", "Super Like", "First Impression", "Platinum", "Gold", "Plus", "Upgrade", "Premium", "Subscribe", "Buy"];
    private int _restarts;
    private int _tooltipWaits;
    private bool _emptyRecorded;
    private TinderCard? _card;
    private TinderAppProfile? _current;

    public int Matches { get; private set; }

    /// <summary>Wakes the screen, brings Tinder to the front and opens the Swipe deck.</summary>
    public async Task OpenAsync(CancellationToken ct)
    {
        await device.ShellAsync("input keyevent KEYCODE_WAKEUP", ct);

        for (var attempt = 0; attempt < 8; attempt++)
        {
            var screen = TinderScreen.Parse(await device.DumpAsync(ct));
            if (screen.ForegroundPackage != TinderScreen.Package && screen.PermissionDeny is null)
            {
                logger.LogInformation("[TINDER] Opening the app...");
                await device.ShellAsync($"monkey -p {TinderScreen.Package} -c android.intent.category.LAUNCHER 1", ct);
                await _delay(TimeSpan.FromSeconds(8), ct);
                continue;
            }

            if (await ClearAsync(screen, afterVote: false, ct) is not null)
                continue;

            if (screen.Expanded && screen.CloseProfile is { } close)
            {
                await device.TapAsync(close.CenterX, close.CenterY, ct);
                await _delay(TimeSpan.FromSeconds(2), ct);
                continue;
            }

            if (screen.OnSwipeTab)
                return;

            if (screen.SwipeTab is { } tab)
            {
                await device.TapAsync(tab.CenterX, tab.CenterY, ct);
                await _delay(TimeSpan.FromSeconds(3), ct);
                continue;
            }

            await device.BackAsync(ct); // a chat or another page: back out to the tabs
            await _delay(TimeSpan.FromSeconds(2), ct);
        }

        await StopAsync("Could not get to the Swipe deck.", ct);
    }

    public async Task<TinderAppProfile?> CurrentAsync(CancellationToken ct)
    {
        var screen = await ReadAsync(ct);
        if (screen.Card is null && !screen.Expanded)
            screen = await WaitForCardsAsync(screen, ct);
        if (screen.Card is null && !screen.Expanded)
        {
            await RecordEmptyDeckAsync(screen, ct);
            return null;
        }

        if (screen.Expanded && screen.CloseProfile is { } stale) // left open by an earlier run: start from the card
        {
            await device.TapAsync(stale.CenterX, stale.CenterY, ct);
            await _delay(TimeSpan.FromSeconds(2), ct);
            screen = await ReadAsync(ct);
        }

        var card = screen.Card ?? await StopAsync<TinderCard>("No card on the deck after closing the profile.", ct);
        if (card.Group)
        {
            // Double Date pairs and Group Hangouts squads: never a like for a solo account, so no need to open them.
            _card = card;
            _current = new TinderAppProfile(TinderAppProfile.IdOf(card.Name, null, 0, "group"), card.Name, null, null, 0, null, "",
                false, PassReason: "a Double Date or group card");
            return _current;
        }
        if (card.OpenProfile is not { } open)
            return await StopAsync<TinderAppProfile>("The card has no \"Open profile\" button.", ct);

        await device.TapAsync(open.CenterX, open.CenterY, ct);
        await _delay(TimeSpan.FromSeconds(2), ct);
        screen = await ReadAsync(ct);
        if (!screen.Expanded)
        {
            await _delay(TimeSpan.FromSeconds(2), ct);
            screen = await ReadAsync(ct);
        }
        if (!screen.Expanded)
            return await StopAsync<TinderAppProfile>("The profile did not open.", ct);
        if (screen.ExpandedName is { } shown && card.Name is { } name && shown != name)
            return await StopAsync<TinderAppProfile>($"The profile that opened is not the card's ({LogMask.Name(shown)} vs {LogMask.Name(name)}).", ct);

        // Scroll the profile to its end ("Report {name}"), keeping every text once, in order.
        var texts = new List<string>();
        void AddTexts(TinderScreen s) { foreach (var t in s.ProfileTexts.Where(t => !texts.Contains(t))) texts.Add(t); }
        AddTexts(screen);
        for (var i = 0; i < MaxProfileScrolls && !screen.ProfileEnd; i++)
        {
            var before = texts.Count;
            await device.DragAsync(540, 1900, 540, 1100, ct);
            await _delay(TimeSpan.FromMilliseconds(1200), ct);
            screen = await ReadAsync(ct);
            if (!screen.Expanded)
                return await StopAsync<TinderAppProfile>("The profile closed while it was being read.", ct);
            AddTexts(screen);
            if (texts.Count == before && i > 0) break; // nothing new twice in a row: the end
        }

        var lines = card.Lines.ToList();
        var distance = TinderScreen.DistanceKm(lines) ?? TinderScreen.DistanceKm(texts);
        var place = lines.FirstOrDefault(l => TinderScreen.DistanceKm([l]) is null);
        var bio = string.Join("\n", texts);
        var photos = card.PhotoCount ?? 0;

        _card = card;
        _current = new TinderAppProfile(TinderAppProfile.IdOf(card.Name, card.Age, photos, bio), card.Name, card.Age, distance, photos, place, bio, card.Verified);
        return _current;
    }

    public async Task<TinderAppVote?> VoteAsync(bool like, CancellationToken ct)
    {
        if (_current is null || _card is null)
            return null;

        var screen = await ReadAsync(ct);
        if (screen.Expanded ? screen.ExpandedName != _card.Name : screen.Card?.Fingerprint != _card.Fingerprint)
            return null;
        if ((like ? screen.Like : screen.Pass) is not { } button)
            return null;

        await device.TapAsync(button.CenterX, button.CenterY, ct);
        await _delay(TimeSpan.FromMilliseconds(1800), ct);

        var retried = false;
        for (var check = 0; check < 4; check++)
        {
            var after = await ReadAsync(ct, afterVote: like);
            var moved = !after.Expanded && (after.Card is null || after.Card.Fingerprint != _card.Fingerprint);
            if (moved)
            {
                var vote = new TinderAppVote(_current.Id, like);
                _card = null;
                _current = null;
                return vote;
            }

            // The "Reply to …?" reminder can slide in as the vote lands and swallow it: the profile closes and the same
            // card is back on the deck. Vote once more with the deck's own button, on that same card only.
            if (!retried && check >= 1 && !after.Expanded && after.Card?.Fingerprint == _card.Fingerprint &&
                (like ? after.Like : after.Pass) is { } again)
            {
                retried = true;
                logger.LogInformation("[TINDER] The card is still there: voting again from the deck.");
                await device.TapAsync(again.CenterX, again.CenterY, ct);
                await _delay(TimeSpan.FromMilliseconds(1800), ct);
                continue;
            }
            await _delay(TimeSpan.FromSeconds(2), ct);
        }
        return null; // the card is still there: the taps did not vote
    }

    /// <summary>
    /// An empty deck may just be loading: wait a moment, then restart the app (a couple of times per run at most) and
    /// look again before calling it empty.
    /// </summary>
    private async Task<TinderScreen> WaitForCardsAsync(TinderScreen screen, CancellationToken ct)
    {
        while (true)
        {
            for (var i = 0; i < EmptyDeckChecks && screen.Card is null && !screen.Expanded; i++)
            {
                await _delay(TimeSpan.FromSeconds(3), ct);
                screen = await ReadAsync(ct);
            }

            if (screen.Card is not null || screen.Expanded || _restarts >= MaxRestartsPerRun)
                return screen;

            _restarts++;
            logger.LogInformation("[TINDER] The deck looks empty: restarting the app in case it is stuck loading.");
            await device.ShellAsync($"am force-stop {TinderScreen.Package}", ct);
            await _delay(TimeSpan.FromSeconds(2), ct);
            await OpenAsync(ct);
            screen = await ReadAsync(ct);
        }
    }

    private async Task RecordEmptyDeckAsync(TinderScreen screen, CancellationToken ct)
    {
        if (_emptyRecorded) return;
        _emptyRecorded = true;
        logger.LogInformation("[TINDER] Empty deck. Screen says: {Texts}",
            screen.Texts.Count == 0 ? "(nothing)" : string.Join(" | ", screen.Texts.Take(12)));
        await ScreenshotAsync("tinder-empty", ct);
    }

    /// <summary>Dumps the screen and clears what can safely be cleared; stops on anything else.</summary>
    private async Task<TinderScreen> ReadAsync(CancellationToken ct, bool afterVote = false)
    {
        var screen = TinderScreen.Parse(await device.DumpAsync(ct));
        for (var i = 0; i < 5; i++)
        {
            var next = await ClearAsync(screen, afterVote, ct);
            if (next is null) return await SettleAsync(screen, ct);
            screen = next;
        }
        return await SettleAsync(screen, ct);
    }

    /// <summary>Handles one known interruption and returns the new screen, or null when there is nothing to clear.</summary>
    private async Task<TinderScreen?> ClearAsync(TinderScreen screen, bool afterVote, CancellationToken ct)
    {
        if (screen.PermissionDeny is { } deny)
        {
            logger.LogInformation("[TINDER] Declining a permission request.");
            return await TapAndReadAsync(deny, ct);
        }

        if (screen.ForegroundPackage != TinderScreen.Package)
            return null;

        if (screen.MatchScreen)
        {
            if (afterVote) Matches++;
            logger.LogInformation("[TINDER] It's a match!");
            await device.BackAsync(ct); // the opener goes out at the start of the next run
            await _delay(TimeSpan.FromSeconds(2), ct);
            return TinderScreen.Parse(await device.DumpAsync(ct));
        }

        if (screen.Decline is { } decline)
        {
            // Promo sheets slide up: tap the decline only once it has stopped moving, so the tap cannot land on "Boost now".
            await _delay(TimeSpan.FromMilliseconds(1200), ct);
            var settled = TinderScreen.Parse(await device.DumpAsync(ct));
            if (settled.Decline != decline)
                return settled;
            logger.LogInformation("[TINDER] Declining a promo (\"{Text}\").", screen.Texts.FirstOrDefault(t => t.Length > 3) ?? "sheet");
            return await TapAndReadAsync(decline, ct);
        }

        if (screen.ReminderClose is { } reminder)
        {
            // Its X sits right on top of the deck's Rewind button, which would undo the last vote if the reminder slid
            // away under the tap. So: only once it has stopped moving, and only on the part of the X above Rewind.
            await _delay(TimeSpan.FromMilliseconds(1200), ct);
            var settled = TinderScreen.Parse(await device.DumpAsync(ct));
            if (settled.ReminderClose != reminder)
                return settled;
            var y = reminder.Top + Math.Max(8, reminder.Height / 6);
            if (screen.Rewind is { } rewind && y >= rewind.Top - 8)
                return await StopAsync<TinderScreen>("The reminder's close button is over the Rewind button: not tapping it.", ct);
            logger.LogInformation("[TINDER] Closing a \"Reply to …?\" reminder.");
            await device.TapAsync(reminder.CenterX, y, ct);
            await _delay(TimeSpan.FromMilliseconds(1500), ct);
            return TinderScreen.Parse(await device.DumpAsync(ct));
        }

        if (screen.Tooltip is { } tooltip)
        {
            // A tip bubble ("Get more views with Boost"): most go away by themselves. Wait for that; tap one only if it
            // stays and is not about something paid (tapping those may open the feature).
            var text = screen.Texts.FirstOrDefault() ?? "";
            if (++_tooltipWaits <= 2)
            {
                await _delay(TimeSpan.FromMilliseconds(2500), ct);
                return TinderScreen.Parse(await device.DumpAsync(ct));
            }
            if (PaidWords.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)))
                return await StopAsync<TinderScreen>($"A tip about a paid feature stays on screen (\"{text}\"): not tapping it.", ct);
            _tooltipWaits = 0;
            logger.LogInformation("[TINDER] Closing a tooltip (\"{Text}\").", text);
            return await TapAndReadAsync(tooltip, ct);
        }

        _tooltipWaits = 0;
        return null;
    }

    private async Task<TinderScreen> TapAndReadAsync(Bounds b, CancellationToken ct)
    {
        await device.TapAsync(b.CenterX, b.CenterY, ct);
        await _delay(TimeSpan.FromMilliseconds(1500), ct);
        return TinderScreen.Parse(await device.DumpAsync(ct));
    }

    /// <summary>The screen must be the deck or an open profile; otherwise stop (with a screenshot).</summary>
    private async Task<TinderScreen> SettleAsync(TinderScreen screen, CancellationToken ct)
    {
        if (screen.ForegroundPackage != TinderScreen.Package)
            await StopAsync($"Tinder is not on screen ({screen.ForegroundPackage ?? "nothing"}).", ct);
        if (!screen.Expanded && !screen.OnSwipeTab)
            await StopAsync($"Not on the Swipe deck. Screen says: {string.Join(" | ", screen.Texts.Take(8))}", ct);
        return screen;
    }

    private async Task ScreenshotAsync(string prefix, CancellationToken ct, Action<string>? saved = null)
    {
        if (string.IsNullOrEmpty(options.ScreenshotDir)) return;
        try
        {
            Directory.CreateDirectory(options.ScreenshotDir);
            var path = Path.Combine(options.ScreenshotDir, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            await device.ScreenshotAsync(path, ct);
            if (saved is null) logger.LogInformation("[TINDER] Screenshot: {Path}", path);
            else saved(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not save a screenshot: {Error}", ex.Message);
        }
    }

    private async Task StopAsync(string reason, CancellationToken ct)
    {
        await ScreenshotAsync("tinder-stop", ct, path => reason += $" Screenshot: {path}");
        throw new TinderStopException(reason);
    }

    private async Task<T> StopAsync<T>(string reason, CancellationToken ct)
    {
        await StopAsync(reason, ct);
        throw new UnreachableException();
    }
}
