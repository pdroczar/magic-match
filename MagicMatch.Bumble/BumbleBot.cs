using MagicMatch.Core;
using Microsoft.Extensions.Logging;

namespace MagicMatch.Bumble;

/// <summary>The Bumble deck, as the bot sees it. Implemented on the Android app (<see cref="AndroidBumblePage"/>); faked in tests.</summary>
public interface IBumblePage
{
    /// <summary>The profile on top of the deck, fully read. Null when the deck is empty.</summary>
    Task<BumbleProfile?> CurrentAsync(CancellationToken ct);

    /// <summary>Votes on that profile with the app's own buttons; returns the vote once the card is gone, or null if it was not.</summary>
    Task<BumbleVote?> VoteAsync(bool like, CancellationToken ct);
}

public sealed class BumbleStopException(string message) : DeviceStopException(message);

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

            LogProfile(profile);

            if (decision.Like && options.MaxLikesPerExecution > 0 && summary.Likes >= options.MaxLikesPerExecution)
            {
                logger.LogInformation("[BUMBLE] Like cap for this run reached ({Max}).", options.MaxLikesPerExecution);
                break;
            }

            logger.LogInformation("{Mark} {Action} ({Reason})", decision.Like ? "V" : "X", decision.Like ? "Like" : "Pass", decision.Reason);

            var vote = await page.VoteAsync(decision.Like, ct)
                ?? throw new BumbleStopException(
                    "The vote was not confirmed: the card is still on screen (out of votes, a paywall, or the app changed). Stopping.");

            if (vote.PersonId != profile.Id)
                throw new BumbleStopException(
                    $"The app voted on a different profile than the one evaluated ({vote.PersonId} vs {profile.Id}). Stopping to stay safe.");

            if (vote.IsLike != decision.Like)
                throw new BumbleStopException(
                    $"The app sent a {(vote.IsLike ? "like" : "pass")} instead of a {(decision.Like ? "like" : "pass")}. Stopping.");

            if (vote.IsLike) summary.Likes++; else summary.Passes++;

            logger.LogInformation(Separator);
            await _delay(TimeSpan.FromMilliseconds(options.VoteDelayMs.Next()), ct);
        }

        return LogSummary(summary);
    }

    /// <summary>Reads and evaluates the card on top without voting (so the deck never moves).</summary>
    private async Task<BumbleSummary> DryRunAsync(BumbleSummary summary, CancellationToken ct)
    {
        var profile = await page.CurrentAsync(ct);
        if (profile is null)
        {
            logger.LogInformation("[BUMBLE] No profiles in the deck.");
            return LogSummary(summary);
        }

        var decision = _filter.Evaluate(profile.ToFacts());
        summary.Seen++;
        if (decision.Like) summary.Likes++; else summary.Passes++;
        LogProfile(profile);
        logger.LogInformation("{Mark} would {Action} ({Reason})", decision.Like ? "V" : "X", decision.Like ? "like" : "pass", decision.Reason);
        return LogSummary(summary);
    }

    private void LogProfile(BumbleProfile p) =>
        logger.LogInformation("{Name}, {Age} | {City} | {Photos} photos{Verified}{Bio}",
            LogMask.Name(p.Name), p.Age?.ToString() ?? "?", p.City ?? "?", p.PhotoCount,
            p.Verified ? " | verified" : "", p.Bio is null ? "" : " | bio");

    private BumbleSummary LogSummary(BumbleSummary summary)
    {
        logger.LogInformation("[BUMBLE] === Summary ===");
        logger.LogInformation("[BUMBLE] Profiles: {Seen} | Likes: {Likes} | Passes: {Passes}{DryRun}",
            summary.Seen, summary.Likes, summary.Passes, options.DryRun ? " (dry run: nothing sent)" : "");
        return summary;
    }
}
