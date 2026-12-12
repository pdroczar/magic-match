using System.Net;
using MagicMatch.Bot;
using MagicMatch.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MagicMatch.Tests;

public class ApiAndBotTests
{
    private static readonly Func<TimeSpan, CancellationToken, Task> NoDelay = (_, _) => Task.CompletedTask;

    private static string RecsJson(int count, int startId = 1)
    {
        var birth = DateTime.Today.AddYears(-28).AddDays(-30).ToString("yyyy-MM-dd");
        var results = Enumerable.Range(startId, count).Select(i =>
            "{\"type\":\"user\",\"distance_mi\":3,\"s_number\":" + (1000 + i) +
            ",\"user\":{\"_id\":\"u" + i + "\",\"name\":\"Ana" + i + "\",\"bio\":\"oi\",\"birth_date\":\"" + birth +
            "T00:00:00.000Z\",\"photos\":[{\"id\":\"p" + i + "a\"},{\"id\":\"p" + i + "b\"}]}}");
        return "{\"meta\":{\"status\":200},\"data\":{\"results\":[" + string.Join(",", results) + "]}}";
    }

    private static (MagicMatchBot bot, FakeTinder fake) Bot(FakeTinder fake, Action<Dictionary<string, string?>>? configure = null)
    {
        var options = FakeTinder.Options(configure);
        return (new MagicMatchBot(options, fake.Service(options), NullLogger.Instance, NoDelay), fake);
    }

    [Fact]
    public async Task Sends_web_headers_and_token()
    {
        var fake = new FakeTinder().Ok("GET /v2/recs/core", RecsJson(0));
        var options = FakeTinder.Options(e =>
        {
            e["TINDER_APP_VERSION"] = "1234567";
            e["TINDER_LOCALE"] = "en";
        });

        await fake.Service(options).GetRecsCoreAsync();

        var request = Assert.Single(fake.Requests);
        Assert.Equal("test-token", request.Headers.GetValues("x-auth-token").Single());
        Assert.Equal("device-1", request.Headers.GetValues("persistent-device-id").Single());
        Assert.Equal("web", request.Headers.GetValues("platform").Single());
        Assert.Equal("1234567", request.Headers.GetValues("tinder-version").Single());
        Assert.Contains("locale=en", request.RequestUri!.Query);
    }

    [Fact]
    public async Task Pass_uses_GET_with_s_number_in_query()
    {
        var fake = new FakeTinder().Ok("GET /pass/u1");
        var options = FakeTinder.Options();

        await fake.Service(options).PassAsync("u1", 777);

        var request = Assert.Single(fake.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Contains("s_number=777", request.RequestUri!.Query);
    }

    [Fact]
    public async Task Pass_falls_back_to_POST_when_GET_is_not_allowed_and_remembers_it()
    {
        var fake = new FakeTinder()
            .On("GET /pass/u1", HttpStatusCode.MethodNotAllowed)
            .Ok("POST /pass/*");
        var service = fake.Service(FakeTinder.Options());

        await service.PassAsync("u1", 1);
        await service.PassAsync("u2", 2);

        Assert.Equal(1, fake.Count("GET /pass/u1"));
        Assert.Equal(1, fake.Count("POST /pass/u1"));
        Assert.Equal(1, fake.Count("POST /pass/u2"));
    }

    [Fact]
    public async Task Message_body_contains_only_the_message()
    {
        var fake = new FakeTinder().Ok("POST /user/matches/m1", """{"_id":"msg1","message":"oi"}""");

        var sent = await fake.Service(FakeTinder.Options()).SendMessageAsync("m1", "oi");

        Assert.Equal("msg1", sent.Id);
        Assert.Equal("""{"message":"oi"}""", fake.Bodies.Single());
    }

    [Fact]
    public async Task Unauthorized_is_fatal_with_actionable_message()
    {
        var fake = new FakeTinder().On("GET /v2/recs/core", HttpStatusCode.Unauthorized);

        var ex = await Assert.ThrowsAsync<TinderApiException>(() => fake.Service(FakeTinder.Options()).GetRecsCoreAsync());

        Assert.True(ex.IsFatal);
        Assert.Contains("TINDER_AUTH_TOKEN", ex.Message);
    }

    [Fact]
    public async Task Retry_handler_retries_429_then_succeeds_and_never_retries_401()
    {
        var fake = new FakeTinder()
            .On("GET /a", HttpStatusCode.TooManyRequests, times: 2)
            .Ok("GET /a", times: 2)
            .On("GET /b", HttpStatusCode.Unauthorized);
        var waits = new List<TimeSpan>();
        var client = new HttpClient(new RetryHandler(NullLogger.Instance, 3, (t, _) => { waits.Add(t); return Task.CompletedTask; })
        {
            InnerHandler = fake
        }) { BaseAddress = new Uri("https://api.gotinder.com") };

        var ok = await client.GetAsync("/a");
        var unauthorized = await client.GetAsync("/b");

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], waits);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Equal(1, fake.Count("GET /b"));
    }

    [Fact]
    public async Task Bot_likes_and_passes_with_current_request_shapes()
    {
        var fake = new FakeTinder()
            .Ok("GET /v2/recs/core", RecsJson(2))
            .Ok("POST /like/*", """{"status":200,"match":true,"likes_remaining":50}""")
            .Ok("GET /pass/*");
        var (bot, _) = Bot(fake, e => e["TINDER_MIN_PHOTOS"] = "2");

        var summary = await bot.ProcessRecsAsync();

        Assert.Equal(2, summary.Likes);
        Assert.Equal(2, summary.NewMatches);
        Assert.Equal(50, summary.LikesRemaining);
        Assert.Contains("\"s_number\":1001", fake.Bodies[1]);
        Assert.Contains("\"liked_content_id\":\"p1a\"", fake.Bodies[1]);
    }

    [Fact]
    public async Task Bot_stops_swiping_when_out_of_likes()
    {
        var fake = new FakeTinder()
            .Ok("GET /v2/recs/core", RecsJson(5))
            .Ok("POST /like/*", """{"status":200,"match":false,"likes_remaining":0}""");
        var (bot, _) = Bot(fake, e => e["TINDER_RECS_REQUESTS_PER_EXECUTION"] = "3");

        var summary = await bot.ProcessRecsAsync();

        Assert.Equal(1, summary.Likes);
        Assert.Equal(1, fake.Count("GET /v2/recs/core"));
        Assert.Equal(1, fake.Requests.Count(r => r.RequestUri!.AbsolutePath.StartsWith("/like/")));
    }

    [Fact]
    public async Task Bot_stops_when_like_is_rate_limited_without_counting_it()
    {
        var fake = new FakeTinder()
            .Ok("GET /v2/recs/core", RecsJson(3))
            .Ok("POST /like/*", """{"status":200,"likes_remaining":0,"rate_limited_until":1797000000000}""");
        var (bot, _) = Bot(fake);

        var summary = await bot.ProcessRecsAsync();

        Assert.Equal(0, summary.Likes);
    }

    [Fact]
    public async Task Bot_respects_like_cap_per_execution()
    {
        var fake = new FakeTinder()
            .Ok("GET /v2/recs/core", RecsJson(5))
            .Ok("POST /like/*", """{"status":200,"match":false,"likes_remaining":90}""");
        var (bot, _) = Bot(fake, e => e["TINDER_MAX_LIKES_PER_EXECUTION"] = "2");

        var summary = await bot.ProcessRecsAsync();

        Assert.Equal(2, summary.Likes);
    }

    [Fact]
    public async Task Bot_stops_requesting_recs_when_deck_is_empty()
    {
        var fake = new FakeTinder().Ok("GET /v2/recs/core", RecsJson(0));
        var (bot, _) = Bot(fake, e => e["TINDER_RECS_REQUESTS_PER_EXECUTION"] = "5");

        await bot.ProcessRecsAsync();

        Assert.Equal(1, fake.Count("GET /v2/recs/core"));
    }

    [Fact]
    public async Task Bot_aborts_run_on_401_instead_of_continuing()
    {
        var fake = new FakeTinder()
            .Ok("GET /v2/recs/core", RecsJson(3))
            .On("POST /like/*", HttpStatusCode.Unauthorized);
        var (bot, _) = Bot(fake);

        await Assert.ThrowsAsync<TinderApiException>(() => bot.RunOnceAsync());
        Assert.Equal(1, fake.Requests.Count(r => r.RequestUri!.AbsolutePath.StartsWith("/like/")));
    }

    [Fact]
    public async Task Dry_run_reads_but_never_writes()
    {
        var fake = new FakeTinder()
            .Ok("GET /v2/recs/core", RecsJson(3))
            .Ok("GET /v2/matches", """
                {"meta":{"status":200},"data":{"matches":[{"_id":"m1","message_count":0,"person":{"_id":"x","name":"Bia"}}]}}
                """);
        var (bot, _) = Bot(fake, e =>
        {
            e["TINDER_DRY_RUN"] = "true";
            e["TINDER_MIN_PHOTOS"] = "5"; // all three get "passed"
        });

        await bot.RunOnceAsync();

        Assert.All(fake.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.Equal(3, fake.Requests.Count); // likes you (404 here), recs, matches
    }

    [Fact]
    public async Task Greets_only_new_open_matches()
    {
        var fake = new FakeTinder()
            .Ok("GET /v2/matches", """
                {"meta":{"status":200},"data":{"matches":[
                  {"_id":"m1","message_count":0,"person":{"_id":"a","name":"Bia"}},
                  {"_id":"m2","message_count":3,"person":{"_id":"b","name":"Cris"}},
                  {"_id":"m3","message_count":0,"dead":true,"person":{"_id":"c","name":"Duda"}}
                ]}}
                """)
            .Ok("POST /user/matches/m1", """{"_id":"msg"}""", times: 2);
        var (bot, _) = Bot(fake, e => e["TINDER_MESSAGE"] = "Oi {{NAME}}. Tudo bem?");

        var sent = await bot.ProcessMatchesAsync();

        Assert.Equal(2, sent);
        Assert.Equal(["""{"message":"Oi Bia"}""", """{"message":"Tudo bem?"}"""], fake.Bodies.Skip(1));
        Assert.Contains("message=0", fake.Requests[0].RequestUri!.Query);
    }

    private static string LikesYouJson(int count, string? next = null)
    {
        var recs = RecsJson(count, startId: 100);
        var results = recs[(recs.IndexOf("\"results\":") + 10)..^2];
        var token = next is null ? "" : ",\"next_page_token\":\"" + next + "\"";
        return "{\"meta\":{\"status\":200},\"data\":{\"results\":" + results + token + "}}";
    }

    [Fact]
    public async Task Likes_back_people_who_liked_you_before_swiping()
    {
        var fake = new FakeTinder()
            .Ok("GET /v2/fast-match", LikesYouJson(3))
            .Ok("POST /like/*", """{"status":200,"match":true,"likes_remaining":999}""", times: 3);
        var (bot, _) = Bot(fake);

        var summary = await bot.ProcessLikesYouAsync();

        Assert.Equal(3, summary.Likes);
        Assert.Equal(3, summary.NewMatches);
        Assert.Contains("count=100", fake.Requests[0].RequestUri!.Query);
        Assert.DoesNotContain(fake.Requests, r => r.RequestUri!.AbsolutePath.StartsWith("/pass/"));
    }

    [Fact]
    public async Task Like_back_follows_next_page_token()
    {
        var fake = new FakeTinder()
            .Ok("GET /v2/fast-match", LikesYouJson(2, next: "abc"))
            .Ok("GET /v2/fast-match", LikesYouJson(0))
            .Ok("POST /like/*", """{"status":200,"match":true}""");
        var (bot, _) = Bot(fake);

        await bot.ProcessLikesYouAsync();

        Assert.Equal(2, fake.Count("GET /v2/fast-match"));
        Assert.Contains("page_token=abc", fake.Requests.Last(r => r.RequestUri!.AbsolutePath == "/v2/fast-match").RequestUri!.Query);
    }

    [Fact]
    public async Task Like_back_skips_profiles_failing_the_filter_and_respects_its_own_cap()
    {
        var fake = new FakeTinder()
            .Ok("GET /v2/fast-match", LikesYouJson(5))
            .Ok("POST /like/*", """{"status":200,"match":true}""");
        var (bot, _) = Bot(fake, e =>
        {
            e["TINDER_MAX_LIKE_BACKS_PER_EXECUTION"] = "2";
            e["TINDER_MAX_LIKES_PER_EXECUTION"] = "1"; // swipe cap does not limit like-backs
        });

        var summary = await bot.ProcessLikesYouAsync();

        Assert.Equal(2, summary.Likes);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Unavailable_likes_you_list_does_not_stop_swiping(HttpStatusCode status)
    {
        var fake = new FakeTinder()
            .On("GET /v2/fast-match", status)
            .Ok("GET /v2/recs/core", RecsJson(1))
            .Ok("POST /like/*", """{"status":200,"match":false}""")
            .Ok("GET /v2/matches", """{"meta":{"status":200},"data":{"matches":[]}}""");
        var (bot, _) = Bot(fake);

        await bot.RunOnceAsync();

        Assert.Equal(1, fake.Count("GET /v2/recs/core"));
        Assert.Equal(1, fake.Count("GET /v2/matches"));
    }

    [Fact]
    public async Task Unauthorized_likes_you_list_stops_the_run()
    {
        var fake = new FakeTinder().On("GET /v2/fast-match", HttpStatusCode.Unauthorized);
        var (bot, _) = Bot(fake);

        await Assert.ThrowsAsync<TinderApiException>(() => bot.RunOnceAsync());
        Assert.Equal(0, fake.Count("GET /v2/recs/core"));
    }

    [Fact]
    public async Task Like_back_can_be_turned_off()
    {
        var fake = new FakeTinder();
        var (bot, _) = Bot(fake, e => e["TINDER_LIKE_BACK"] = "false");

        await bot.ProcessLikesYouAsync();

        Assert.Empty(fake.Requests);
    }
}
