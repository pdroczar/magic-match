using MagicMatch.Configuration;
using MagicMatch.Models;
using MagicMatch.Services;
using Microsoft.Extensions.Logging;

namespace MagicMatch.Bot;

public sealed class MagicMatchBot(
    BotOptions options,
    TinderApiService api,
    ILogger logger,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private const string Separator = "----------";
    private readonly RecFilter _filter = new(options);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    /// <summary>One pass: swipe on recommendations, then greet new matches.</summary>
    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        await ProcessRecsAsync(ct);
        await ProcessMatchesAsync(ct);
    }

    /// <summary>Loops until <see cref="BotOptions.MaxErrors"/> consecutive failures, or a fatal API error.</summary>
    public async Task RunForeverAsync(CancellationToken ct = default)
    {
        var consecutiveErrors = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(ct);
                consecutiveErrors = 0;
            }
            catch (TinderApiException ex) when (ex.IsFatal)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                consecutiveErrors++;
                logger.LogError(ex, "Execution failed ({Attempt}/{MaxErrors}).", consecutiveErrors, options.MaxErrors);

                if (consecutiveErrors >= options.MaxErrors)
                {
                    logger.LogError("Max consecutive errors reached ({MaxErrors}). Stopping.", options.MaxErrors);
                    throw;
                }
            }

            var waitMinutes = options.BetweenExecutionsMinutes.Next();
            logger.LogInformation(Separator);
            logger.LogInformation("Waiting {WaitMinutes} minutes before next execution...", waitMinutes);
            logger.LogInformation(Separator);
            await _delay(TimeSpan.FromMinutes(waitMinutes), ct);
        }
    }

    public async Task<RecsSummary> ProcessRecsAsync(CancellationToken ct = default)
    {
        logger.LogInformation("[RECS] Starting recommendations processing{DryRun}...", options.DryRun ? " (DRY RUN)" : "");
        logger.LogInformation(Separator);

        var summary = new RecsSummary();
        var seen = new HashSet<string>();

        for (var request = 1; request <= options.RecsRequestsPerExecution; request++)
        {
            logger.LogInformation("[RECS] Requesting recommendations ({Request}/{Total})...", request, options.RecsRequestsPerExecution);
            var response = await api.GetRecsCoreAsync(ct);
            EnsureOk(response.Meta, "recs");

            var batch = response.Data?.Results?
                .Where(r => !string.IsNullOrEmpty(r.User?.Id) && seen.Add(r.User!.Id!))
                .ToList() ?? [];

            if (batch.Count == 0)
            {
                // An empty deck usually means the pool is exhausted or a temporary soft block.
                logger.LogInformation("[RECS] No new recommendations. Stopping swipes for this run.");
                break;
            }

            logger.LogInformation("[RECS] Received {Count} new profiles.", batch.Count);
            logger.LogInformation(Separator);
            await WaitAsync(options.RecsDelayMs, ct);

            var stop = await SwipeBatchAsync(batch, summary, ct);
            if (stop) break;
        }

        logger.LogInformation("[RECS] === Summary ===");
        logger.LogInformation("[RECS] Profiles: {Total} | Likes: {Likes} | Passes: {Passes} | New matches: {Matches} | Failed: {Failed}{DryRun}",
            summary.Seen, summary.Likes, summary.Passes, summary.NewMatches, summary.Failed, options.DryRun ? " (dry run: nothing sent)" : "");
        if (summary.LikesRemaining is { } remaining)
            logger.LogInformation("[RECS] Likes remaining today: {Remaining}", remaining);

        return summary;
    }

    /// <returns><c>true</c> when the run should stop swiping (out of likes or like cap reached).</returns>
    private async Task<bool> SwipeBatchAsync(List<Result> batch, RecsSummary summary, CancellationToken ct)
    {
        foreach (var rec in batch)
        {
            var user = rec.User!;
            var decision = _filter.Evaluate(rec);
            summary.Seen++;

            logger.LogInformation("{Name}, {Age} | {Distance:F1} km | {Photos} photos",
                user.Name, decision.Age?.ToString() ?? "?", decision.DistanceKm, decision.PhotoCount);

            try
            {
                if (decision.Like)
                {
                    if (summary.Likes >= options.MaxLikesPerExecution)
                    {
                        logger.LogInformation("[RECS] Like cap for this run reached ({Max}). Stopping swipes.", options.MaxLikesPerExecution);
                        return true;
                    }

                    logger.LogInformation("V Like ({Reason})", decision.Reason);
                    var stop = await LikeAsync(rec, summary, ct);
                    if (stop) return true;
                }
                else
                {
                    logger.LogInformation("X Pass ({Reason})", decision.Reason);
                    await PassAsync(rec, summary, ct);
                }
            }
            catch (TinderApiException ex) when (!ex.IsFatal)
            {
                summary.Failed++;
                logger.LogWarning("Swipe failed: {Error}", ex.Message);
            }

            logger.LogInformation(Separator);
            await WaitAsync(options.RecsDelayMs, ct);
        }

        return false;
    }

    private async Task<bool> LikeAsync(Result rec, RecsSummary summary, CancellationToken ct)
    {
        if (options.DryRun)
        {
            summary.Likes++;
            return false;
        }

        var photoId = rec.User!.Photos?.FirstOrDefault(p => !string.IsNullOrEmpty(p.Id))?.Id;
        var response = await api.LikeAsync(rec.User.Id!, rec.SNumber, photoId, ct);

        if (response.LikesRemaining is { } remaining)
            summary.LikesRemaining = remaining;

        if (response.Status != 200 && response.Status != 0)
        {
            summary.Failed++;
            logger.LogWarning("Like returned status {Status}.", response.Status);
            return false;
        }

        if (response.RateLimitedUntil is > 0)
        {
            // rate_limited_until is only sent when the like itself was rejected for quota.
            LogOutOfLikes(response);
            return true;
        }

        summary.Likes++;
        if (response.IsMatch)
        {
            summary.NewMatches++;
            logger.LogInformation("It's a match with {Name}!", rec.User.Name);
        }

        if (response.IsOutOfLikes)
        {
            LogOutOfLikes(response);
            return true;
        }

        return false;
    }

    private void LogOutOfLikes(LikeResponse response)
    {
        var resetsAt = response.RateLimitedUntil is > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(response.RateLimitedUntil.Value).ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : "unknown";
        logger.LogWarning("[RECS] Out of likes for today (resets at {ResetsAt}). Stopping swipes.", resetsAt);
    }

    private async Task PassAsync(Result rec, RecsSummary summary, CancellationToken ct)
    {
        if (!options.DryRun)
        {
            var response = await api.PassAsync(rec.User!.Id!, rec.SNumber, ct);
            if (response.Status != 200 && response.Status != 0)
            {
                summary.Failed++;
                logger.LogWarning("Pass returned status {Status}.", response.Status);
                return;
            }
        }

        summary.Passes++;
    }

    public async Task<int> ProcessMatchesAsync(CancellationToken ct = default)
    {
        logger.LogInformation(Separator);
        logger.LogInformation("[MATCHES] Looking for new matches without messages{DryRun}...", options.DryRun ? " (DRY RUN)" : "");
        logger.LogInformation(Separator);

        var response = await api.GetNewMatchesAsync(options.MatchesPageSize, ct);
        EnsureOk(response.Meta, "matches");

        var pending = response.Data?.Matches?
            .Where(m => !string.IsNullOrEmpty(m.Id) && m.Person is not null && m.MessageCount == 0 && !m.Closed && !m.Dead)
            .ToList() ?? [];

        logger.LogInformation("[MATCHES] {Count} new match(es) to greet.", pending.Count);

        var messagesSent = 0;

        foreach (var match in pending)
        {
            var parts = MessageComposer.Compose(options.Message, match.Person!.Name, options.MessageSeparator);
            if (parts.Count == 0)
            {
                logger.LogWarning("[MATCHES] TINDER_MESSAGE is empty. Skipping all matches.");
                break;
            }

            logger.LogInformation("Match: {Name} ({Parts} message(s))", match.Person.Name, parts.Count);

            try
            {
                foreach (var part in parts)
                {
                    logger.LogInformation("> {Message}", part);

                    if (!options.DryRun)
                    {
                        var sent = await api.SendMessageAsync(match.Id!, part, ct);
                        if (string.IsNullOrEmpty(sent.Id))
                        {
                            logger.LogWarning("Message was not acknowledged. Skipping the rest for this match.");
                            break;
                        }
                    }

                    messagesSent++;
                    await WaitAsync(options.MessagesDelayMs, ct);
                }
            }
            catch (TinderApiException ex) when (!ex.IsFatal)
            {
                logger.LogWarning("Could not message {Name}: {Error}", match.Person.Name, ex.Message);
            }

            logger.LogInformation(Separator);
            await WaitAsync(options.MatchesDelayMs, ct);
        }

        logger.LogInformation("[MATCHES] === Summary ===");
        logger.LogInformation("[MATCHES] Messages {Verb}: {Sent} to {Matches} match(es)",
            options.DryRun ? "that would be sent" : "sent", messagesSent, pending.Count);
        return messagesSent;
    }

    private static void EnsureOk(Meta? meta, string what)
    {
        if (meta is not null && meta.Status != 200)
            throw new TinderApiException((System.Net.HttpStatusCode)meta.Status, $"Unexpected status {meta.Status} in {what} response.");
    }

    private Task WaitAsync(DelayRange range, CancellationToken ct) =>
        _delay(TimeSpan.FromMilliseconds(range.Next()), ct);
}

public sealed class RecsSummary
{
    public int Seen { get; set; }
    public int Likes { get; set; }
    public int Passes { get; set; }
    public int NewMatches { get; set; }
    public int Failed { get; set; }
    public int? LikesRemaining { get; set; }
}
