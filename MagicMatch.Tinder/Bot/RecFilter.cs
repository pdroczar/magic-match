using MagicMatch.Configuration;
using MagicMatch.Core;
using MagicMatch.Models;

namespace MagicMatch.Bot;

public sealed record RecDecision(bool Like, string Reason, int? Age, double DistanceKm, int PhotoCount);

/// <summary>Maps a Tinder card to <see cref="ProfileFacts"/> and runs the shared <see cref="ProfileFilter"/>.</summary>
public sealed class RecFilter(BotOptions options, Func<DateTime>? today = null)
{
    private const double KmPerMile = 1.60934;
    private readonly ProfileFilter _filter = new(options.Criteria);
    private readonly Func<DateTime> _today = today ?? (() => DateTime.Today);

    public RecDecision Evaluate(Result rec)
    {
        var user = rec.User;
        var age = CalculateAge(user?.BirthDate, _today());
        var distanceKm = rec.DistanceMi * KmPerMile;
        var photoCount = user?.Photos?.Count ?? 0;

        var decision = _filter.Evaluate(new ProfileFacts(user?.Id, user?.Name, age, distanceKm, photoCount, user?.Bio));
        return new RecDecision(decision.Like, decision.Reason, age, distanceKm, photoCount);
    }

    public static int? CalculateAge(DateTime? birthDate, DateTime today) => ProfileFilter.CalculateAge(birthDate, today);
}
