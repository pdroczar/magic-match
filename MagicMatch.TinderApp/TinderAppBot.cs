using System.Security.Cryptography;
using System.Text;
using MagicMatch.Core;
using Microsoft.Extensions.Logging;

namespace MagicMatch.TinderApp;

/// <summary>A profile as read from the Tinder app: the card's front, then the full profile scrolled to its end.</summary>
/// <param name="PassReason">Set when the card is never a like, whatever the filters say (a Double Date pair, a group).</param>
public sealed record TinderAppProfile(
    string Id, string? Name, int? Age, double? DistanceKm, int PhotoCount, string? Place, string Bio, bool Verified, string? PassReason = null)
{
    public ProfileFacts ToFacts() => new(Id, Name, Age, DistanceKm, PhotoCount, Bio);

    /// <summary>A stable id for logs and vote checks: the app shows no ids, so it is a hash of what the profile says.</summary>
    public static string IdOf(string? name, int? age, int photos, string bio) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{name}\n{age}\n{photos}\n{bio}")))[..12].ToLowerInvariant();
}

public sealed record TinderAppVote(string PersonId, bool IsLike);

/// <summary>The Tinder Swipe deck, as the bot sees it. Implemented on the Android app (<see cref="AndroidTinderPage"/>); faked in tests.</summary>
public interface ITinderPage
{
    /// <summary>The profile on top of the deck, fully read. Null when the deck is empty.</summary>
    Task<TinderAppProfile?> CurrentAsync(CancellationToken ct);

    /// <summary>Likes or passes that profile with the app's own buttons; returns the vote once the card is gone, or null if it was not.</summary>
    Task<TinderAppVote?> VoteAsync(bool like, CancellationToken ct);
}

public sealed class TinderStopException(string message) : DeviceStopException(message);

public sealed class TinderAppSummary
{
    public int Seen { get; set; }
    public int Likes { get; set; }
    public int Passes { get; set; }
}

public sealed class TinderAppBot(
    TinderAppOptions options,
    ITinderPage page,
    ILogger logger,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private const string Separator = "----------";
    private readonly ProfileFilter _filter = new(options.Criteria);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<TinderAppSummary> RunAsync(CancellationToken ct = default)
    {
        var summary = new TinderAppSummary();
        logger.LogInformation("[TINDER] Starting{DryRun}...", options.DryRun ? " (DRY RUN)" : "");
        logger.LogInformation(Separator);

        while (summary.Seen < options.MaxProfilesPerExecution)
        {
            var profile = await page.CurrentAsync(ct);
            if (profile is null)
            {
                logger.LogInformation("[TINDER] No more profiles in the deck.");
                break;
            }

            var decision = profile.PassReason is { } reason ? new ProfileDecision(false, reason) : _filter.Evaluate(profile.ToFacts());
            summary.Seen++;
            LogProfile(profile);

            if (options.DryRun)
            {
                if (decision.Like) summary.Likes++; else summary.Passes++;
                logger.LogInformation("{Mark} would {Action} ({Reason})", decision.Like ? "V" : "X", decision.Like ? "like" : "pass", decision.Reason);
                break; // reading a profile does not move the deck, so one card is all a dry run can see
            }

            if (decision.Like && options.MaxLikesPerExecution > 0 && summary.Likes >= options.MaxLikesPerExecution)
            {
                logger.LogInformation("[TINDER] Like cap for this run reached ({Max}).", options.MaxLikesPerExecution);
                break;
            }

            logger.LogInformation("{Mark} {Action} ({Reason})", decision.Like ? "V" : "X", decision.Like ? "Like" : "Pass", decision.Reason);

            var vote = await page.VoteAsync(decision.Like, ct)
                ?? throw new TinderStopException(
                    "The vote was not confirmed: the card is still on screen (a paywall, a limit, or the app changed). Stopping.");

            if (vote.PersonId != profile.Id)
                throw new TinderStopException(
                    $"The app voted on a different profile than the one evaluated ({vote.PersonId} vs {profile.Id}). Stopping to stay safe.");

            if (vote.IsLike != decision.Like)
                throw new TinderStopException(
                    $"The app sent a {(vote.IsLike ? "like" : "pass")} instead of a {(decision.Like ? "like" : "pass")}. Stopping.");

            if (vote.IsLike) summary.Likes++; else summary.Passes++;

            logger.LogInformation(Separator);
            await _delay(TimeSpan.FromMilliseconds(options.VoteDelayMs.Next()), ct);
        }

        logger.LogInformation("[TINDER] === Summary ===");
        logger.LogInformation("[TINDER] Profiles: {Seen} | Likes: {Likes} | Passes: {Passes}{DryRun}",
            summary.Seen, summary.Likes, summary.Passes, options.DryRun ? " (dry run: nothing sent)" : "");
        return summary;
    }

    private void LogProfile(TinderAppProfile p) =>
        logger.LogInformation("{Name}, {Age} | {Distance} | {Photos} photos{Verified}{Bio}",
            LogMask.Name(p.Name), p.Age?.ToString() ?? "?", p.DistanceKm is { } km ? $"{km:F0} km" : p.Place ?? "?", p.PhotoCount,
            p.Verified ? " | verified" : "", p.Bio.Length == 0 ? "" : " | bio");
}
