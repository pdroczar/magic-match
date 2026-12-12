using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace MagicMatch.Bumble;

/// <summary>
/// Drives the real bumble.com web app in a browser with the user's own session.
/// The page's own code talks to Bumble (and signs its requests); the bot only watches that
/// traffic and presses the same like/pass controls a person would. It never solves challenges:
/// a sign-in page or a CAPTCHA stops the run.
/// </summary>
public sealed class PlaywrightBumblePage : IBumblePage, IAsyncDisposable
{
    private const string AppUrl = "https://bumble.com/app";

    // Keyboard shortcuts first, then the action buttons, as a fallback.
    private static readonly string[] LikeButtons = ["[data-qa-role='encounters-action-like']", ".encounters-action--like"];
    private static readonly string[] PassButtons = ["[data-qa-role='encounters-action-dislike']", ".encounters-action--dislike"];

    private readonly BumbleOptions _options;
    private readonly ILogger _logger;
    private readonly List<BumbleProfile> _deck = [];
    private readonly HashSet<string> _known = [];
    private readonly Channel<BumbleVote> _votes = Channel.CreateUnbounded<BumbleVote>();
    private readonly SemaphoreSlim _deckChanged = new(0);

    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IPage? _page;
    private bool _loggedKeys;

    public PlaywrightBumblePage(BumbleOptions options, ILogger logger)
    {
        _options = options;
        _logger = logger;
    }

    public IReadOnlyList<BumbleProfile> LoadedDeck
    {
        get { lock (_deck) return _deck.ToList(); }
    }

    public async Task OpenAsync(CancellationToken ct)
    {
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new() { Headless = _options.Headless });

        var context = await _browser.NewContextAsync(new()
        {
            Locale = "en-US",
            TimezoneId = "America/New_York",
            ViewportSize = new() { Width = 1366, Height = 900 },
        });

        await context.AddCookiesAsync([
            new Cookie { Name = "session", Value = _options.Session!, Domain = ".bumble.com", Path = "/", Secure = true, HttpOnly = true },
            new Cookie { Name = "session_cookie_name", Value = "session", Domain = ".bumble.com", Path = "/", Secure = true },
        ]);

        _page = await context.NewPageAsync();
        _page.Response += async (_, response) => await OnResponseAsync(response);
        _page.Request += (_, request) => OnRequest(request);

        await _page.GotoAsync(AppUrl, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
        await Task.Delay(3000, ct);
        await EnsureUsableAsync();
    }

    public async Task<BumbleProfile?> CurrentAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (true)
        {
            lock (_deck)
            {
                if (_deck.Count > 0) return _deck[0];
            }

            await EnsureUsableAsync();

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero) return null;
            await _deckChanged.WaitAsync(remaining < TimeSpan.FromSeconds(2) ? remaining : TimeSpan.FromSeconds(2), ct);
        }
    }

    public async Task<BumbleVote?> VoteAsync(bool like, CancellationToken ct)
    {
        while (_votes.Reader.TryRead(out _)) { } // drop anything stale

        await _page!.Keyboard.PressAsync(like ? "ArrowRight" : "ArrowLeft");
        var vote = await WaitForVoteAsync(ct);

        if (vote is null)
        {
            foreach (var selector in like ? LikeButtons : PassButtons)
            {
                var button = _page.Locator(selector).First;
                if (await button.CountAsync() == 0) continue;

                _logger.LogInformation("Keyboard vote not seen; clicking {Selector}.", selector);
                await button.ClickAsync(new() { Timeout = 5000 });
                vote = await WaitForVoteAsync(ct);
                break;
            }
        }

        if (vote is not null)
        {
            lock (_deck)
            {
                var index = _deck.FindIndex(p => p.Id == vote.PersonId);
                if (index >= 0) _deck.RemoveAt(index);
            }
        }
        else
        {
            await EnsureUsableAsync();
        }

        return vote;
    }

    private async Task<BumbleVote?> WaitForVoteAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.VoteTimeoutMs);
        try
        {
            return await _votes.Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private void OnRequest(IRequest request)
    {
        if (!request.Url.Contains(BumbleProtocol.VoteMarker, StringComparison.Ordinal)) return;

        var vote = BumbleProtocol.ParseVoteRequest(request.PostData);
        if (vote is not null) _votes.Writer.TryWrite(vote);
    }

    private async Task OnResponseAsync(IResponse response)
    {
        if (!response.Url.Contains(BumbleProtocol.EncountersMarker, StringComparison.Ordinal)) return;

        try
        {
            var json = await response.TextAsync();
            var profiles = BumbleProtocol.ParseEncounters(json, out var keys);

            if (!_loggedKeys && keys.Count > 0)
            {
                _loggedKeys = true;
                _logger.LogDebug("Encounter user fields: {Keys}", string.Join(", ", keys));
            }

            lock (_deck)
            {
                foreach (var p in profiles.Where(p => _known.Add(p.Id)))
                    _deck.Add(p);
            }

            _logger.LogInformation("[BUMBLE] Page loaded {Count} profiles.", profiles.Count);
            _deckChanged.Release();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not read an encounters response: {Error}", ex.Message);
        }
    }

    /// <summary>Stops the run if Bumble sent us to sign-in or put up a challenge.</summary>
    private async Task EnsureUsableAsync()
    {
        var url = _page!.Url;
        if (!url.Contains("/app", StringComparison.OrdinalIgnoreCase))
            throw new BumbleStopException(
                $"bumble.com opened {new Uri(url).AbsolutePath} instead of the app: the session expired. " +
                "Copy a fresh 'session' cookie from bumble.com into BUMBLE_SESSION.");

        foreach (var frame in _page.Frames)
        {
            var frameUrl = frame.Url.ToLowerInvariant();
            if (frameUrl.Contains("captcha") || frameUrl.Contains("arkoselabs") || frameUrl.Contains("challenge"))
                throw new BumbleStopException(
                    "Bumble is showing a verification challenge. Open bumble.com yourself, complete it, and pause the bot for a while.");
        }

        if (await _page.Locator("text=/verify (it's|you are) (you|human)/i").CountAsync() > 0)
            throw new BumbleStopException("Bumble is asking to verify it's you. Open bumble.com yourself and pause the bot.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null) await _browser.CloseAsync();
        _playwright?.Dispose();
    }
}
