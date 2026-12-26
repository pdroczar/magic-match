using MagicMatch.Core;
using Microsoft.Extensions.Logging;

namespace MagicMatch.Hinge;

/// <summary>The Hinge Discover deck, as the bot sees it. Implemented on the Android app (<see cref="AndroidHingePage"/>); faked in tests.</summary>
public interface IHingePage
{
    /// <summary>The profile on the Discover card, fully read. Null when there are no more profiles.</summary>
    Task<HingeProfile?> CurrentAsync(CancellationToken ct);

    /// <summary>Likes (a photo, with no comment) or skips that profile; returns the vote once the card is gone, or null if it was not.</summary>
    Task<HingeVote?> VoteAsync(bool like, CancellationToken ct);
}

public sealed class HingeStopException(string message) : DeviceStopException(message);

/// <summary>Hinge takes no likes until enough waiting matches are answered. About the account, not the profile on the card.</summary>
public sealed class HingeRepliesDueException()
    : DeviceStopException("Hinge takes no likes now: too many matches are waiting for a reply (8 or more).");

public sealed class HingeSummary
{
    public int Seen { get; set; }
    public int Likes { get; set; }
    public int Skips { get; set; }
}

public sealed class HingeBot(
    HingeOptions options,
    IHingePage page,
    ILogger logger,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private const string Separator = "----------";
    private readonly ProfileFilter _filter = new(options.Criteria);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<HingeSummary> RunAsync(CancellationToken ct = default)
    {
        var summary = new HingeSummary();
        logger.LogInformation("[HINGE] Starting{DryRun}...", options.DryRun ? " (DRY RUN)" : "");
        logger.LogInformation(Separator);

        while (summary.Seen < options.MaxProfilesPerExecution)
        {
            var profile = await page.CurrentAsync(ct);
            if (profile is null)
            {
                logger.LogInformation("[HINGE] No more profiles in Discover.");
                break;
            }

            var decision = _filter.Evaluate(profile.ToFacts());
            summary.Seen++;
            LogProfile(profile);

            if (options.DryRun)
            {
                if (decision.Like) summary.Likes++; else summary.Skips++;
                logger.LogInformation("{Mark} would {Action} ({Reason})", decision.Like ? "V" : "X", decision.Like ? "like" : "skip", decision.Reason);
                break; // reading the card does not move the deck, so one card is all a dry run can see
            }

            if (decision.Like && options.MaxLikesPerExecution > 0 && summary.Likes >= options.MaxLikesPerExecution)
            {
                logger.LogInformation("[HINGE] Like cap for this run reached ({Max}).", options.MaxLikesPerExecution);
                break;
            }

            logger.LogInformation("{Mark} {Action} ({Reason})", decision.Like ? "V" : "X", decision.Like ? "Like" : "Skip", decision.Reason);

            HingeVote? vote;
            try
            {
                vote = await page.VoteAsync(decision.Like, ct);
            }
            catch (HingeRepliesDueException ex)
            {
                // Every like would be refused, so the card is left for a later run instead of being skipped.
                logger.LogWarning("[HINGE] {Reason} Answer or end chats under \"Your turn\" in Matches; likes resume by themselves after that.", ex.Message);
                break;
            }

            if (vote is null)
                throw new HingeStopException(
                    "The vote was not confirmed: the card is still on screen (a paywall, a limit, or the app changed). Stopping.");

            if (vote.PersonId != profile.Id)
                throw new HingeStopException(
                    $"The app voted on a different profile than the one evaluated ({vote.PersonId} vs {profile.Id}). Stopping to stay safe.");

            if (vote.IsLike != decision.Like)
                throw new HingeStopException(
                    $"The app sent a {(vote.IsLike ? "like" : "skip")} instead of a {(decision.Like ? "like" : "skip")}. Stopping.");

            if (vote.IsLike) summary.Likes++; else summary.Skips++;

            logger.LogInformation(Separator);
            await _delay(TimeSpan.FromMilliseconds(options.VoteDelayMs.Next()), ct);
        }

        logger.LogInformation("[HINGE] === Summary ===");
        logger.LogInformation("[HINGE] Profiles: {Seen} | Likes: {Likes} | Skips: {Skips}{DryRun}",
            summary.Seen, summary.Likes, summary.Skips, options.DryRun ? " (dry run: nothing sent)" : "");
        return summary;
    }

    private void LogProfile(HingeProfile p) =>
        logger.LogInformation("{Name}, {Age} | {Place} | {Prompts} prompts{Verified}",
            LogMask.Name(p.Name), p.Age?.ToString() ?? "?", p.Place ?? "?", p.Prompts.Count, p.Verified ? " | verified" : "");
}
