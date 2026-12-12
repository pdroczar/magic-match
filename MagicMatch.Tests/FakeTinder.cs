using System.Net;
using System.Text;
using MagicMatch.Configuration;
using MagicMatch.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MagicMatch.Tests;

/// <summary>In-memory stand-in for api.gotinder.com. Routes are matched on "METHOD /path".</summary>
public sealed class FakeTinder : HttpMessageHandler
{
    private readonly Dictionary<string, Queue<Func<HttpRequestMessage, HttpResponseMessage>>> _routes = new();

    public List<HttpRequestMessage> Requests { get; } = [];
    public List<string> Bodies { get; } = [];

    public FakeTinder On(string route, HttpStatusCode status, string json = "{}", int times = 1)
    {
        if (!_routes.TryGetValue(route, out var queue))
            _routes[route] = queue = new Queue<Func<HttpRequestMessage, HttpResponseMessage>>();

        for (var i = 0; i < times; i++)
            queue.Enqueue(request => new HttpResponseMessage(status)
            {
                RequestMessage = request,
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });

        return this;
    }

    public FakeTinder Ok(string route, string json = """{"status":200}""", int times = 1) =>
        On(route, HttpStatusCode.OK, json, times);

    public int Count(string route) =>
        Requests.Count(r => Route(r) == route);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));

        var route = Route(request);
        if (_routes.TryGetValue(route, out var queue) && queue.Count > 0)
            return queue.Count == 1 ? queue.Peek()(request) : queue.Dequeue()(request);

        // Prefix routes, e.g. "POST /like/*"
        var wildcard = _routes.Keys.FirstOrDefault(k => k.EndsWith('*') && route.StartsWith(k[..^1]));
        if (wildcard is not null && _routes[wildcard].Count > 0)
        {
            var q = _routes[wildcard];
            return q.Count == 1 ? q.Peek()(request) : q.Dequeue()(request);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request, Content = new StringContent($"no route for {route}") };
    }

    private static string Route(HttpRequestMessage r) => $"{r.Method} {r.RequestUri!.AbsolutePath}";

    public static BotOptions Options(Action<Dictionary<string, string?>>? configure = null)
    {
        var env = new Dictionary<string, string?>
        {
            ["TINDER_AUTH_TOKEN"] = "test-token",
            ["TINDER_PERSISTENT_DEVICE_ID"] = "device-1",
            ["TINDER_MIN_AGE"] = "20",
            ["TINDER_MAX_AGE"] = "40",
            ["TINDER_MAX_DISTANCE_KM"] = "20",
            ["TINDER_MIN_PHOTOS"] = "2",
            ["TINDER_RECS_REQUESTS_PER_EXECUTION"] = "1",
        };
        configure?.Invoke(env);
        return BotOptions.FromLookup(k => env.GetValueOrDefault(k));
    }

    public TinderApiService Service(BotOptions options) =>
        new(options, NullLogger.Instance, this);
}
