using MagicMatch.Bot;
using MagicMatch.Models;

namespace MagicMatch.Tests;

public class RecFilterTests
{
    private static readonly DateTime Today = new(2026, 12, 11);

    private static Result Rec(string name = "Ana", int age = 28, int distanceMi = 5, int photos = 4, string? bio = "oi") => new()
    {
        DistanceMi = distanceMi,
        SNumber = 42,
        User = new User
        {
            Id = "u1",
            Name = name,
            Bio = bio,
            BirthDate = Today.AddYears(-age).AddDays(-10),
            Photos = Enumerable.Range(0, photos).Select(i => new Photo { Id = $"p{i}" }).ToList()
        }
    };

    private static RecFilter Filter(Action<Dictionary<string, string?>>? configure = null) =>
        new(FakeTinder.Options(configure), () => Today);

    [Fact]
    public void Likes_profile_that_meets_every_criterion()
    {
        var decision = Filter().Evaluate(Rec());
        Assert.True(decision.Like);
        Assert.Equal(28, decision.Age);
    }

    [Theory]
    [InlineData(19, "age 19 outside 20-40")]
    [InlineData(41, "age 41 outside 20-40")]
    public void Passes_on_age_out_of_range(int age, string reason)
    {
        var decision = Filter().Evaluate(Rec(age: age));
        Assert.False(decision.Like);
        Assert.Equal(reason, decision.Reason);
    }

    [Fact]
    public void Passes_when_too_far()
    {
        // 13 mi ≈ 20.9 km > 20 km
        Assert.False(Filter().Evaluate(Rec(distanceMi: 13)).Like);
        Assert.True(Filter().Evaluate(Rec(distanceMi: 12)).Like);
    }

    [Fact]
    public void Passes_with_too_few_photos() =>
        Assert.False(Filter().Evaluate(Rec(photos: 1)).Like);

    [Fact]
    public void Passes_with_short_name() =>
        Assert.False(Filter().Evaluate(Rec(name: "A")).Like);

    [Fact]
    public void Passes_when_age_is_hidden()
    {
        var rec = Rec();
        rec.User!.BirthDate = null;
        Assert.Equal("age hidden", Filter().Evaluate(rec).Reason);
    }

    [Fact]
    public void Excluded_keyword_matches_case_insensitively()
    {
        var filter = Filter(env => env["TINDER_BIO_EXCLUDE_KEYWORDS"] = "OnlyFans; link ");
        var decision = filter.Evaluate(Rec(bio: "Vem no meu ONLYFANS"));
        Assert.False(decision.Like);
        Assert.Contains("onlyfans", decision.Reason);
    }

    [Fact]
    public void Require_bio_passes_on_empty_bio()
    {
        var filter = Filter(env => env["TINDER_REQUIRE_BIO"] = "true");
        Assert.False(filter.Evaluate(Rec(bio: "  ")).Like);
        Assert.True(filter.Evaluate(Rec(bio: "hello")).Like);
    }

    [Fact]
    public void Age_accounts_for_birthday_not_yet_reached()
    {
        Assert.Equal(28, RecFilter.CalculateAge(new DateTime(1997, 12, 12), Today));
        Assert.Equal(30, RecFilter.CalculateAge(new DateTime(1996, 12, 11), Today));
    }
}
