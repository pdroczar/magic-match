using MagicMatch.Configuration;
using MagicMatch.Models;

namespace MagicMatch.Bot;

public sealed record RecDecision(bool Like, string Reason, int? Age, double DistanceKm, int PhotoCount);

/// <summary>Decides like/pass for a recommendation card. Pure logic, no I/O.</summary>
public sealed class RecFilter(BotOptions options, Func<DateTime>? today = null)
{
    private const double KmPerMile = 1.60934;
    private readonly Func<DateTime> _today = today ?? (() => DateTime.Today);

    public RecDecision Evaluate(Result rec)
    {
        var user = rec.User;
        var age = CalculateAge(user?.BirthDate, _today());
        var distanceKm = rec.DistanceMi * KmPerMile;
        var photoCount = user?.Photos?.Count ?? 0;

        RecDecision Pass(string reason) => new(false, reason, age, distanceKm, photoCount);

        if (user is null || string.IsNullOrEmpty(user.Id))
            return Pass("missing user");

        if ((user.Name?.Trim().Length ?? 0) < options.MinNameLength)
            return Pass($"name shorter than {options.MinNameLength}");

        if (age is null)
            return Pass("age hidden");

        if (age < options.MinAge || age > options.MaxAge)
            return Pass($"age {age} outside {options.MinAge}-{options.MaxAge}");

        if (distanceKm > options.MaxDistanceKm)
            return Pass($"distance {distanceKm:F1} km > {options.MaxDistanceKm} km");

        if (photoCount < options.MinPhotos)
            return Pass($"{photoCount} photos < {options.MinPhotos}");

        var bio = user.Bio?.Trim() ?? string.Empty;

        if (options.RequireBio && bio.Length == 0)
            return Pass("empty bio");

        if (options.BioExcludeKeywords.Length > 0)
        {
            var bioLower = bio.ToLowerInvariant();
            var keyword = options.BioExcludeKeywords.FirstOrDefault(bioLower.Contains);
            if (keyword is not null)
                return Pass($"bio contains excluded keyword \"{keyword}\"");
        }

        return new RecDecision(true, "meets criteria", age, distanceKm, photoCount);
    }

    public static int? CalculateAge(DateTime? birthDate, DateTime today)
    {
        if (birthDate is null) return null;
        var age = today.Year - birthDate.Value.Year;
        if (birthDate.Value.Date > today.AddYears(-age)) age--;
        return age;
    }
}
