using MagicMatch.Bot;
using MagicMatch.Configuration;
using MagicMatch.Core;

namespace MagicMatch.Tests;

public class OptionsAndMessageTests
{
    [Fact]
    public void Message_fills_name_and_splits_on_separator()
    {
        var parts = MessageComposer.Compose("Oi {{NAME}}. Tudo bem? ", "Ana ", ".");
        Assert.Equal(["Oi Ana", "Tudo bem?"], parts);
    }

    [Fact]
    public void Message_with_custom_separator_keeps_periods()
    {
        var parts = MessageComposer.Compose("Oi {{NAME}}!|Vi que você curte café... qual o melhor de BH?", "Ana", "|");
        Assert.Equal(["Oi Ana!", "Vi que você curte café... qual o melhor de BH?"], parts);
    }

    [Fact]
    public void Message_without_separator_is_a_single_message()
    {
        var parts = MessageComposer.Compose("Hi {{NAME}}! Quick question: beach day or city day? 😄", "Ana", ".");
        Assert.Single(parts);
    }

    [Fact]
    public void Options_read_env_and_fix_inverted_ranges()
    {
        var options = FakeTinder.Options(env =>
        {
            env["TINDER_DELAY_RECS_MIN_MS"] = "9000";
            env["TINDER_DELAY_RECS_MAX_MS"] = "3000";
            env["TINDER_MAX_DISTANCE_KM"] = "12.5";
            env["TINDER_DRY_RUN"] = "true";
            env["TINDER_MATCHES_PAGE_SIZE"] = "500";
        });

        Assert.Equal(new DelayRange(3000, 9000), options.RecsDelayMs);
        Assert.Equal(12.5, options.MaxDistanceKm);
        Assert.True(options.DryRun);
        Assert.Equal(100, options.MatchesPageSize);
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void Validate_reports_missing_token_and_bad_age_range()
    {
        var options = BotOptions.FromLookup(k => k switch
        {
            "TINDER_MIN_AGE" => "40",
            "TINDER_MAX_AGE" => "30",
            _ => null
        });

        var errors = options.Validate();
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Contains("TINDER_AUTH_TOKEN"));
    }

    [Fact]
    public void Max_likes_defaults_to_unlimited()
    {
        Assert.Equal(int.MaxValue, FakeTinder.Options().MaxLikesPerExecution);
        Assert.Equal(5, FakeTinder.Options(e => e["TINDER_MAX_LIKES_PER_EXECUTION"] = "5").MaxLikesPerExecution);
    }

    [Fact]
    public void Picks_one_opener_per_match_from_several_lines()
    {
        const string template = "Hey {{NAME}}! A?\r\n\nHi {{NAME}}! B?\n  Yo {{NAME}}! C?  ";
        var picked = Enumerable.Range(0, 200).Select(i => MessageComposer.PickVariant(template, new Random(i))).Distinct().ToList();

        Assert.Equal(3, picked.Count);
        Assert.All(picked, v => Assert.DoesNotContain("\n", v));
        Assert.Equal("Only one", MessageComposer.PickVariant("Only one"));
    }
}
