using MagicMatch.Core;
using Microsoft.Extensions.Logging;

namespace MagicMatch.Bumble;

/// <summary>The bumble.com tab, as the bot sees it. Implemented with Playwright; faked in tests.</summary>
public interface IBumblePage
{
    /// <summary>The profile currently on screen (head of the deck), waiting for more cards if needed. Null when the deck is empty.</summary>
    Task<BumbleProfile?> CurrentAsync(CancellationToken ct);

    /// <summary>Every card the page has loaded and not voted on yet, in deck order.</summary>
    IReadOnlyList<BumbleProfile> LoadedDeck { get; }

    /// <summary>Votes on the card on screen through the page's own UI and returns the vote the page actually sent, or null if none was seen.</summary>
    Task<BumbleVote?> VoteAsync(bool like, CancellationToken ct);
}

public sealed class BumbleStopException(string message) : Exception(message);

public sealed class BumbleSummary
{
    public int Seen { get; set; }
    public int Likes { get; set; }
    public int Passes { get; set; }
}

public sealed class BumbleBot(
    BumbleOptions options,
    IBumblePage page,
    ILogger logger,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private const string Separator = "----------";
    private readonly ProfileFilter _filter = new(options.Criteria);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<BumbleSummary> RunAsync(CancellationToken ct = default)
    {
        var summary = new BumbleSummary();
        logger.LogInformation("[BUMBLE] Starting{DryRun}...", options.DryRun ? " (DRY RUN)" : "");
        logger.LogInformation(Separator);

        if (options.DryRun)
            return await DryRunAsync(summary, ct);

        while (summary.Seen < options.MaxProfilesPerExecution)
        {
            var profile = await page.CurrentAsync(ct);
            if (profile is null)
            {
                logger.LogInformation("[BUMBLE] No more profiles in the deck.");
                break;
            }

            var decision = _filter.Evaluate(profile.ToFacts());
            summary.Seen++;

            logger.LogInformation("{Name}, {Age} | {Distance} | {Photos} photos",
                LogMask.Name(profile.Name), profile.Age?.ToString() ?? "?",
                profile.DistanceKm is { } km ? $"{km:F1} km" : profile.DistanceText ?? "? km",
                profile.PhotoCount);

            if (decision.Like && summary.Likes >= options.MaxLikesPerExecution)
            {
                logger.LogInformation("[BUMBLE] Like cap for this run reached ({Max}).", options.MaxLikesPerExecution);
                break;
            }

            logger.LogInformation("{Mark} {Action} ({Reason})", decision.Like ? "V" : "X", decision.Like ? "Like" : "Pass", decision.Reason);

            var vote = await page.VoteAsync(decision.Like, ct)
                ?? throw new BumbleStopException(
                    "The vote was not confirmed by the page (out of votes, a paywall, or the page changed). Stopping.");

            if (vote.PersonId != profile.Id)
                throw new BumbleStopException(
                    $"The page voted on a different profile than the one evaluated ({vote.PersonId} vs {profile.Id}). Stopping to stay safe.");

            if (vote.IsLike != decision.Like)
                throw new BumbleStopException(
                    $"The page sent a {(vote.IsLike ? "like" : "pass")} instead of a {(decision.Like ? "like" : "pass")}. Stopping.");

            if (vote.IsLike) summary.Likes++; else summary.Passes++;

            logger.LogInformation(Separator);
            await _delay(TimeSpan.FromMilliseconds(options.VoteDelayMs.Next()), ct);
        }

        return LogSummary(summary);
    }

    /// <summary>Evaluates every card the page loaded, without voting (so the deck never moves).</summary>
    private async Task<BumbleSummary> DryRunAsync(BumbleSummary summary, CancellationToken ct)
    {
        if (await page.CurrentAsync(ct) is null)
        {
            logger.LogInformation("[BUMBLE] No profiles in the deck.");
            return LogSummary(summary);
        }

        foreach (var profile in page.LoadedDeck.Take(options.MaxProfilesPerExecution))
        {
            var decision = _filter.Evaluate(profile.ToFacts());
            summary.Seen++;
            if (decision.Like) summary.Likes++; else summary.Passes++;

            logger.LogInformation("{Name}, {Age} | {Distance} | {Photos} photos",
                LogMask.Name(profile.Name), profile.Age?.ToString() ?? "?",
                profile.DistanceKm is { } km ? $"{km:F1} km" : profile.DistanceText ?? "? km",
                profile.PhotoCount);
            logger.LogInformation("{Mark} {Action} ({Reason})", decision.Like ? "V" : "X", decision.Like ? "Like" : "Pass", decision.Reason);
        }

        return LogSummary(summary);
    }

    private BumbleSummary LogSummary(BumbleSummary summary)
    {
        logger.LogInformation("[BUMBLE] === Summary ===");
        logger.LogInformation("[BUMBLE] Profiles: {Seen} | Likes: {Likes} | Passes: {Passes}{DryRun}",
            summary.Seen, summary.Likes, summary.Passes, options.DryRun ? " (dry run: nothing sent)" : "");
        return summary;
    }
}
