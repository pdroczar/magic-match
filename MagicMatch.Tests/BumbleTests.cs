using MagicMatch.Bumble;
using Microsoft.Extensions.Logging.Abstractions;

namespace MagicMatch.Tests;

public class BumbleTests
{
    private const string Encounters = """
        {"body":[{"message_type":81,"client_encounters":{"results":[
          {"user":{"user_id":"b1","name":"Sofia","age":27,"distance_long":"3 miles away",
                   "albums":[{"photos":[{},{},{}]},{"photos":[{}]}],
                   "profile_fields":[{"id":"aboutme_text","display_value":"Beach and books"}]}},
          {"user":{"user_id":"b2","name":"Laura","age":45,"distance_short":"12 km",
                   "albums":[{"photos":[{},{},{}]}]}},
          {"user":{"name":"no id"}}
        ]}}]}
        """;

    [Fact]
    public void Parses_encounters_into_profiles_in_deck_order()
    {
        var profiles = BumbleProtocol.ParseEncounters(Encounters, out var keys);

        Assert.Equal(["b1", "b2"], profiles.Select(p => p.Id));
        var sofia = profiles[0];
        Assert.Equal("Sofia", sofia.Name);
        Assert.Equal(27, sofia.Age);
        Assert.Equal(4, sofia.PhotoCount);
        Assert.Equal("Beach and books", sofia.Bio);
        Assert.Equal(4.8, sofia.DistanceKm!.Value, 1);
        Assert.Equal(12, profiles[1].DistanceKm);
        Assert.Contains("user_id", keys);
    }

    [Fact]
    public void Unknown_shapes_parse_to_nothing_instead_of_throwing()
    {
        Assert.Empty(BumbleProtocol.ParseEncounters("""{"body":[{"something_else":{}}]}""", out _));
        Assert.Empty(BumbleProtocol.ParseEncounters("""{"no_body":true}""", out _));
    }

    [Theory]
    [InlineData("3 miles away", 4.83)]
    [InlineData("12 km away", 12.0)]
    [InlineData("1,5 km", 1.5)]
    [InlineData("Less than a mile away", 1.61)]
    [InlineData("Nearby", null)]
    [InlineData(null, null)]
    public void Parses_distance_text(string? text, double? km)
    {
        var parsed = BumbleProtocol.ParseDistanceKm(text);
        if (km is null) Assert.Null(parsed);
        else Assert.Equal(km.Value, parsed!.Value, 2);
    }

    [Fact]
    public void Reads_the_vote_the_page_sent()
    {
        var like = BumbleProtocol.ParseVoteRequest(
            """{"$gpb":"badoo.bma.BadooMessage","body":[{"message_type":80,"server_encounters_vote":{"person_id":"b1","vote":2,"vote_source":1}}]}""");
        var pass = BumbleProtocol.ParseVoteRequest(
            """{"body":[{"server_encounters_vote":{"person_id":"b2","vote":3}}]}""");

        Assert.Equal(new BumbleVote("b1", true), like);
        Assert.Equal(new BumbleVote("b2", false), pass);
        Assert.Null(BumbleProtocol.ParseVoteRequest("not json"));
        Assert.Null(BumbleProtocol.ParseVoteRequest(null));
    }

    [Fact]
    public void Bumble_criteria_fall_back_to_tinder_values()
    {
        var env = new Dictionary<string, string?>
        {
            ["BUMBLE_SESSION"] = "s",
            ["TINDER_MIN_AGE"] = "18",
            ["TINDER_MAX_AGE"] = "60",
            ["TINDER_BIO_EXCLUDE_KEYWORDS"] = "onlyfans",
            ["BUMBLE_MAX_AGE"] = "40",
        };
        var options = BumbleOptions.FromLookup(k => env.GetValueOrDefault(k));

        Assert.Equal(18, options.Criteria.MinAge);
        Assert.Equal(40, options.Criteria.MaxAge);
        Assert.Equal(["onlyfans"], options.Criteria.BioExcludeKeywords);
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void Missing_session_is_a_config_error() =>
        Assert.Contains(BumbleOptions.FromLookup(_ => null).Validate(), e => e.Contains("BUMBLE_SESSION"));

    // ---- Bot behavior against a fake page ----

    private sealed class FakePage(params BumbleProfile[] deck) : IBumblePage
    {
        private readonly List<BumbleProfile> _deck = deck.ToList();
        public List<bool> Votes { get; } = [];
        public Func<bool, BumbleProfile, BumbleVote?> Respond { get; set; } = (like, p) => new BumbleVote(p.Id, like);

        public IReadOnlyList<BumbleProfile> LoadedDeck => _deck;

        public Task<BumbleProfile?> CurrentAsync(CancellationToken ct) =>
            Task.FromResult(_deck.FirstOrDefault());

        public Task<BumbleVote?> VoteAsync(bool like, CancellationToken ct)
        {
            Votes.Add(like);
            var current = _deck[0];
            var vote = Respond(like, current);
            if (vote is not null) _deck.RemoveAt(0);
            return Task.FromResult(vote);
        }
    }

    private static BumbleProfile P(string id, int age = 28, int photos = 4) =>
        new(id, "Name" + id, age, 3, "2 miles away", photos, "hi");

    private static BumbleBot Bot(IBumblePage page, Action<Dictionary<string, string?>>? configure = null)
    {
        var env = new Dictionary<string, string?>
        {
            ["BUMBLE_SESSION"] = "s",
            ["BUMBLE_MIN_AGE"] = "20",
            ["BUMBLE_MAX_AGE"] = "40",
            ["BUMBLE_MIN_PHOTOS"] = "2",
            ["BUMBLE_MAX_DISTANCE_KM"] = "30",
        };
        configure?.Invoke(env);
        var options = BumbleOptions.FromLookup(k => env.GetValueOrDefault(k));
        return new BumbleBot(options, page, NullLogger.Instance, (_, _) => Task.CompletedTask);
    }

    [Fact]
    public async Task Likes_and_passes_through_the_page_until_the_deck_ends()
    {
        var page = new FakePage(P("1"), P("2", age: 55), P("3"));

        var summary = await Bot(page).RunAsync();

        Assert.Equal([true, false, true], page.Votes);
        Assert.Equal(2, summary.Likes);
        Assert.Equal(1, summary.Passes);
    }

    [Fact]
    public async Task Stops_at_the_like_cap()
    {
        var page = new FakePage(P("1"), P("2"), P("3"));

        var summary = await Bot(page, e => e["BUMBLE_MAX_LIKES_PER_EXECUTION"] = "2").RunAsync();

        Assert.Equal(2, summary.Likes);
        Assert.Equal(2, page.Votes.Count);
    }

    [Fact]
    public async Task Stops_when_the_page_does_not_confirm_a_vote()
    {
        var page = new FakePage(P("1"), P("2")) { Respond = (_, _) => null };

        await Assert.ThrowsAsync<BumbleStopException>(() => Bot(page).RunAsync());
        Assert.Single(page.Votes);
    }

    [Fact]
    public async Task Stops_when_the_page_voted_on_a_different_profile()
    {
        var page = new FakePage(P("1"), P("2")) { Respond = (like, _) => new BumbleVote("someone-else", like) };

        var ex = await Assert.ThrowsAsync<BumbleStopException>(() => Bot(page).RunAsync());
        Assert.Contains("different profile", ex.Message);
    }

    [Fact]
    public async Task Dry_run_evaluates_the_loaded_deck_without_voting()
    {
        var page = new FakePage(P("1"), P("2", age: 55), P("3", photos: 1));

        var summary = await Bot(page, e => e["BUMBLE_DRY_RUN"] = "true").RunAsync();

        Assert.Empty(page.Votes);
        Assert.Equal(3, summary.Seen);
        Assert.Equal(1, summary.Likes);
        Assert.Equal(2, summary.Passes);
    }
}
