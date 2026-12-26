using MagicMatch.Core;
using Microsoft.Extensions.Logging;

namespace MagicMatch.Hinge;

/// <summary>
/// The Hinge Android app on an emulator, driven like a person would: it reads the Discover card by scrolling
/// through it, likes with the heart on a photo (no comment) or skips with the card's own button. It never talks to
/// Hinge's servers itself, never sends a Rose, and anything it does not recognize stops the run with a screenshot.
/// </summary>
public sealed class AndroidHingePage(
    HingeOptions options,
    IDevice device,
    ILogger logger,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : IHingePage
{
    private const int ScrollPixels = 600;
    private const int MaxScrollsPerCard = 25;
    private const int SettleChecks = 6;
    private const int MaxRetriesPerRun = 3;
    private const int MaxRestartsPerRun = 2;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private HingeProfile? _current;
    private HingeScreen? _last;
    private int _retries;
    private int _restarts;
    private string? _matchScreen;

    public int Matches { get; private set; }

    /// <summary>Wakes the screen, brings Hinge to the front and opens Discover.</summary>
    public async Task OpenAsync(CancellationToken ct)
    {
        await device.ShellAsync("input keyevent KEYCODE_WAKEUP", ct);

        for (var attempt = 0; attempt < 8; attempt++)
        {
            var screen = await DumpAsync(ct);
            if (screen.ForegroundPackage != HingeScreen.Package)
            {
                logger.LogInformation("[HINGE] Opening the app...");
                await device.ShellAsync($"monkey -p {HingeScreen.Package} -c android.intent.category.LAUNCHER 1", ct);
                await _delay(TimeSpan.FromSeconds(8), ct);
                continue;
            }

            if (screen.OnDeck)
                return;

            if (await ClearAsync(screen, afterLike: false, ct))
                continue;

            if (screen.DiscoverTab is { } tab)
            {
                await device.TapAsync(tab.CenterX, tab.CenterY, ct);
                await _delay(TimeSpan.FromSeconds(3), ct);
                // An empty Discover is not an error here: CurrentAsync reports it.
                if ((await DumpAsync(ct)).DiscoverTab is not null) return;
                continue;
            }

            await _delay(TimeSpan.FromSeconds(3), ct); // a loading or transition screen
        }

        await StopAsync("Could not get to Discover.", await DumpAsync(ct), ct);
    }

    public async Task<HingeProfile?> CurrentAsync(CancellationToken ct)
    {
        var screen = await SettleAsync(ct);
        if (!screen.OnDeck)
        {
            // Discover is there but has no card: out of profiles for now ("You've seen everyone...").
            logger.LogInformation("[HINGE] Discover has no card. Screen says: {Texts}", Summary(screen));
            return null;
        }

        // A card left half-read (e.g. an earlier run stopped): scroll it back to its top first.
        for (var i = 0; !screen.AtTop; i++)
        {
            if (i >= 12)
                await StopAsync("Could not scroll the card back to its top.", screen, ct);
            var card = CardOf(screen);
            await device.DragAsync(card.CenterX, card.Top + 300, card.CenterX, card.Bottom - 100, ct);
            screen = await DumpAsync(ct);
        }

        var reading = new HingeCardReading();
        reading.Add(screen);
        for (var i = 0; i < MaxScrollsPerCard; i++)
        {
            var card = CardOf(screen);
            var low = card.Bottom - 300;
            await device.DragAsync(card.CenterX, low, card.CenterX, low - ScrollPixels, ct);
            var next = await DumpAsync(ct);
            if (!next.OnDeck)
                await StopAsync("The card went away while it was being read.", next, ct);
            if (next.Fingerprint == screen.Fingerprint)
                break; // the bottom of the card
            reading.Add(next);
            screen = next;
        }

        _last = screen;
        _current = reading.ToProfile();
        return _current;
    }

    public async Task<HingeVote?> VoteAsync(bool like, CancellationToken ct)
    {
        if (_current is not { } profile || _last is not { } last)
            return null;

        if (like)
        {
            // Any heart fully on screen likes the profile; if none is, scroll back a little until one is.
            var heart = VisibleHeart(last);
            for (var i = 0; heart is null && i < 4; i++)
            {
                var card = CardOf(last);
                await device.DragAsync(card.CenterX, card.Top + 300, card.CenterX, card.Top + 700, ct);
                last = await DumpAsync(ct);
                if (last.Name != profile.Name) return null;
                heart = VisibleHeart(last);
            }
            if (heart is not { } tap)
                return null;
            await device.TapAsync(tap.CenterX, tap.CenterY, ct);
            await _delay(TimeSpan.FromSeconds(2), ct);

            var sheet = await DumpAsync(ct);
            for (var i = 0; sheet.SendLike is null && i < 3; i++)
            {
                await _delay(TimeSpan.FromSeconds(1), ct);
                sheet = await DumpAsync(ct);
            }
            if (sheet.SendLike is not { } send)
                await StopAsync("The like sheet did not open (no \"Send like\" button).", sheet, ct);
            else
                await device.TapAsync(send.CenterX, send.CenterY, ct);
        }
        else
        {
            if (last.Skip is not { } skip) return null;
            await device.TapAsync(skip.CenterX, skip.CenterY, ct);
        }

        await _delay(TimeSpan.FromMilliseconds(1500), ct);
        _matchScreen = null;
        var screen = last;

        // The card is gone once Discover shows another person (or no card at all).
        for (var i = 0; i < SettleChecks; i++)
        {
            screen = await DumpAsync(ct);
            if (like && screen.RepliesDue)
            {
                await device.BackAsync(ct); // close the sheet; nothing on it is for the bot
                throw new HingeRepliesDueException();
            }
            if (await ClearAsync(screen, like, ct))
                continue;
            if (screen.OnDeck && IsAnotherCard(screen, profile))
                return Voted(profile, like);
            if (!screen.OnDeck && screen.DiscoverTab is not null && screen.Card is null)
                return Voted(profile, like);
            await _delay(TimeSpan.FromSeconds(2), ct);
        }

        // Not a match after all: a screen that only talks about matches (a limit, an upsell) and refused the like.
        if (_matchScreen is { } said)
            await StopAsync($"The like was not sent. Hinge said: {said}", screen, ct);

        return null; // the same card is still there: the tap did not vote
    }

    private Bounds? VisibleHeart(HingeScreen screen)
    {
        var card = CardOf(screen);
        return screen.LikeButtons.Where(b => b.Top >= card.Top && b.Bottom <= card.Bottom).Cast<Bounds?>().LastOrDefault();
    }

    private HingeVote Voted(HingeProfile profile, bool like)
    {
        if (_matchScreen is not null)
        {
            Matches++;
            logger.LogInformation("[HINGE] It's a match!");
        }
        _matchScreen = null;
        _current = null;
        _last = null;
        return new HingeVote(profile.Id, like);
    }

    /// <summary>A new card starts at its top with its own name and first prompt.</summary>
    private static bool IsAnotherCard(HingeScreen screen, HingeProfile previous) =>
        screen.Name != previous.Name || (screen.Prompts.Count > 0 && !previous.Prompts.Contains(screen.Prompts[0]));

    /// <summary>Waits for Discover to show a card, clearing known interruptions; stops on anything else.</summary>
    private async Task<HingeScreen> SettleAsync(CancellationToken ct)
    {
        var screen = await DumpAsync(ct);
        for (var i = 0; i < SettleChecks && !screen.OnDeck; i++)
        {
            if (!await ClearAsync(screen, afterLike: false, ct))
                await _delay(TimeSpan.FromSeconds(2), ct);
            screen = await DumpAsync(ct);
        }

        if (screen.OnDeck)
            return screen;
        if (screen.ForegroundPackage != HingeScreen.Package)
            await StopAsync($"Hinge is not on screen ({screen.ForegroundPackage ?? "nothing"}).", screen, ct);
        if (screen.DiscoverTab is null)
            await StopAsync($"Not on Discover. Screen says: {Summary(screen)}", screen, ct);
        return screen;
    }

    /// <summary>Handles one known interruption; true when it did something (so the screen must be read again).</summary>
    private async Task<bool> ClearAsync(HingeScreen screen, bool afterLike, CancellationToken ct)
    {
        if (screen.ForegroundPackage != HingeScreen.Package || screen.OnDeck)
            return false;

        // "Send a Rose instead?" after a like: keep it a like. Never the Rose.
        if (afterLike && screen.SendLikeAnyway is { } anyway)
        {
            logger.LogInformation("[HINGE] Declining the Rose upsell (\"Send Like anyway\").");
            await device.TapAsync(anyway.CenterX, anyway.CenterY, ct);
            await _delay(TimeSpan.FromMilliseconds(1500), ct);
            return true;
        }

        // It looks like a match after a like: go back to Discover (no message is sent). It counts once the card is gone,
        // because limits and upsells talk about "matches" too.
        // (Full screen: Discover's own bottom bar has a "Matches" tab, and Rose upsells talk about "a match" too.)
        if (afterLike && screen.DiscoverTab is null && !screen.Texts.Any(t => t.Contains("Rose", StringComparison.OrdinalIgnoreCase)) &&
            screen.Texts.Any(t => t.Contains("match", StringComparison.OrdinalIgnoreCase)))
        {
            _matchScreen = Summary(screen);
            await device.BackAsync(ct);
            await _delay(TimeSpan.FromMilliseconds(1500), ct);
            return true;
        }

        // An empty "Close sheet" layer that taps and Back cannot close: restart the app (a couple of times per run).
        if (screen.StuckSheet && _restarts < MaxRestartsPerRun)
        {
            _restarts++;
            logger.LogInformation("[HINGE] A stuck sheet covers the screen: restarting the app.");
            await device.ShellAsync($"am force-stop {HingeScreen.Package}", ct);
            await _delay(TimeSpan.FromSeconds(1), ct);
            await device.ShellAsync($"monkey -p {HingeScreen.Package} -c android.intent.category.LAUNCHER 1", ct);
            await _delay(TimeSpan.FromSeconds(8), ct);
            return true;
        }

        // A promo sheet ("Bring out your best using Prompt Feedback ... View feedback / No thanks"): decline it.
        if (screen.Decline is { } decline)
        {
            logger.LogInformation("[HINGE] Declining \"{Title}\".", screen.Texts.FirstOrDefault(t => t.Length > 12) ?? "a promo");
            await device.TapAsync(decline.CenterX, decline.CenterY, ct);
            await _delay(TimeSpan.FromMilliseconds(1500), ct);
            return true;
        }

        // A one-button tip ("See someone you're into? Send a like to help us learn your type." OK): acknowledge it.
        if (screen.TipOk is { } ok)
        {
            logger.LogInformation("[HINGE] Acknowledging a tip (\"{Title}\").", screen.Texts.FirstOrDefault() ?? "OK");
            await device.TapAsync(ok.CenterX, ok.CenterY, ct);
            await _delay(TimeSpan.FromMilliseconds(1500), ct);
            return true;
        }

        // Hinge's own "Something went wrong … Try again" screen: retry, a few times per run at most.
        if (screen.TryAgain is { } retry && _retries < MaxRetriesPerRun)
        {
            _retries++;
            logger.LogInformation("[HINGE] Hinge says something went wrong: tapping \"Try again\".");
            await device.TapAsync(retry.CenterX, retry.CenterY, ct);
            await _delay(TimeSpan.FromSeconds(5), ct);
            return true;
        }

        // A feature intro or promo over Discover: close it with its X, never anything else it offers.
        if (screen.CloseButton is { } close)
        {
            logger.LogInformation("[HINGE] Closing \"{Title}\".", screen.Texts.FirstOrDefault() ?? "a screen over Discover");
            await device.TapAsync(close.CenterX, close.CenterY, ct);
            await _delay(TimeSpan.FromMilliseconds(1500), ct);
            return true;
        }

        return false;
    }

    private Bounds CardOf(HingeScreen screen) =>
        screen.Card ?? new Bounds(0, 300, 1080, 2150); // the card's usual place, if the dump did not mark it scrollable

    private async Task<HingeScreen> DumpAsync(CancellationToken ct) => HingeScreen.Parse(await device.DumpAsync(ct));

    private static string Summary(HingeScreen screen) => string.Join(" | ", screen.Texts.Take(8));

    private async Task StopAsync(string reason, HingeScreen screen, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(options.ScreenshotDir))
        {
            try
            {
                Directory.CreateDirectory(options.ScreenshotDir);
                var path = Path.Combine(options.ScreenshotDir, $"hinge-stop-{DateTime.Now:yyyyMMdd-HHmmss}.png");
                await device.ScreenshotAsync(path, ct);
                reason += $" Screenshot: {path}";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Could not save a screenshot: {Error}", ex.Message);
            }
        }
        throw new HingeStopException(LogMask.Text(reason, screen.Name));
    }
}
