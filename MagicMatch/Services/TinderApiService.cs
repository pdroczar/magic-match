using System.Net;
using System.Text.Json;
using MagicMatch.Configuration;
using MagicMatch.Models;
using Microsoft.Extensions.Logging;
using Refit;

namespace MagicMatch.Services;

public class TinderApiService
{
    private readonly ITinderApi _api;
    private readonly string _locale;
    private readonly ILogger _logger;
    private readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };
    private bool _useLegacyPass;

    public TinderApiService(BotOptions options, ILogger logger, HttpMessageHandler? innerHandler = null)
    {
        _locale = options.Locale;
        _logger = logger;

        var refitSettings = new RefitSettings
        {
            ContentSerializer = new SystemTextJsonContentSerializer(_jsonOptions)
        };

        var handler = new TinderHeadersHandler(options)
        {
            InnerHandler = new RetryHandler(logger)
            {
                InnerHandler = innerHandler ?? new HttpClientHandler()
            }
        };

        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.gotinder.com"),
            Timeout = TimeSpan.FromSeconds(60)
        };

        _api = RestService.For<ITinderApi>(httpClient, refitSettings);
    }

    public Task<RecsCoreResponse> GetRecsCoreAsync(CancellationToken ct = default) =>
        Call(() => _api.GetRecsCoreAsync(_locale, 0, ct));

    public Task<LikeResponse> LikeAsync(string userId, long sNumber, string? photoId, CancellationToken ct = default) =>
        Call(() => _api.LikeAsync(userId, new LikeRequest
        {
            SNumber = sNumber,
            LikedContentId = photoId,
            LikedContentType = "photo"
        }, _locale, ct));

    public async Task<PassResponse> PassAsync(string userId, long sNumber, CancellationToken ct = default)
    {
        if (!_useLegacyPass)
        {
            try
            {
                return await Call(() => _api.PassAsync(userId, sNumber, _locale, ct));
            }
            catch (TinderApiException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                _logger.LogWarning("GET /pass returned {Status}; falling back to POST /pass for the rest of the run.", (int)ex.StatusCode!);
                _useLegacyPass = true;
            }
        }

        return await Call(() => _api.PassLegacyAsync(userId, sNumber, _locale, ct));
    }

    public async Task<LikesYouPage> GetLikesYouAsync(int count, string? pageToken, CancellationToken ct = default)
    {
        var json = await Call(() => _api.GetLikesYouRawAsync(_locale, count, pageToken, ct));
        return LikesYouPage.Parse(json, _jsonOptions);
    }

    public Task<MatchesResponse> GetNewMatchesAsync(int count, CancellationToken ct = default) =>
        Call(() => _api.GetMatchesAsync(_locale, count, message: 0, cancellationToken: ct));

    public Task<SendMessageResponse> SendMessageAsync(string matchId, string message, CancellationToken ct = default) =>
        Call(() => _api.SendMessageAsync(matchId, new SendMessageRequest { Message = message }, _locale, ct));

    private static async Task<T> Call<T>(Func<Task<T>> request)
    {
        try
        {
            return await request();
        }
        catch (ApiException ex)
        {
            throw TinderApiException.From(ex);
        }
    }
}

/// <summary>Adds the headers the Tinder web client sends on every request.</summary>
public class TinderHeadersHandler(BotOptions options) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers;
        headers.TryAddWithoutValidation("accept", "application/json");
        headers.TryAddWithoutValidation("origin", "https://tinder.com");
        headers.TryAddWithoutValidation("referer", "https://tinder.com/");
        headers.TryAddWithoutValidation("platform", "web");
        headers.TryAddWithoutValidation("x-supported-image-formats", "webp,jpeg");

        if (!string.IsNullOrEmpty(options.AuthToken))
            headers.TryAddWithoutValidation("x-auth-token", options.AuthToken);

        if (!string.IsNullOrEmpty(options.PersistentDeviceId))
            headers.TryAddWithoutValidation("persistent-device-id", options.PersistentDeviceId);

        if (!string.IsNullOrEmpty(options.AppVersion))
        {
            headers.TryAddWithoutValidation("app-version", options.AppVersion);
            headers.TryAddWithoutValidation("tinder-version", options.AppVersion);
        }

        if (!string.IsNullOrEmpty(options.UserAgent))
            headers.TryAddWithoutValidation("user-agent", options.UserAgent);

        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// Retries 429 and 5xx with capped exponential backoff (2s, 4s, 8s), honoring Retry-After.
/// Never retries 401/403: those mean the token is dead or the traffic was flagged.
/// </summary>
public class RetryHandler(ILogger logger, int maxRetries = 3, Func<TimeSpan, CancellationToken, Task>? delay = null) : DelegatingHandler
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var response = await base.SendAsync(request, cancellationToken);
            var status = (int)response.StatusCode;
            var retryable = status == 429 || status >= 500;

            if (!retryable || attempt >= maxRetries)
                return response;

            var wait = response.Headers.RetryAfter?.Delta
                       ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null)
                       ?? TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            if (wait > MaxWait) wait = MaxWait;

            logger.LogWarning("{Method} {Path} returned {Status}. Retrying in {Seconds:F0}s ({Attempt}/{Max})...",
                request.Method, request.RequestUri?.AbsolutePath, status, wait.TotalSeconds, attempt + 1, maxRetries);

            response.Dispose();
            await _delay(wait, cancellationToken);
        }
    }
}

public class TinderApiException(HttpStatusCode? statusCode, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;

    /// <summary>The token is invalid or expired: nothing else will work this run.</summary>
    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;

    /// <summary>Forbidden: CAPTCHA, suspicious traffic or a premium feature. Stop and do not retry.</summary>
    public bool IsForbidden => StatusCode == HttpStatusCode.Forbidden;

    /// <summary>Errors that must stop the whole bot, not just the current profile.</summary>
    public bool IsFatal => IsUnauthorized || IsForbidden;

    public static TinderApiException From(ApiException ex)
    {
        var path = ex.Uri?.AbsolutePath ?? "?";
        var status = (int)ex.StatusCode;
        var message = ex.StatusCode switch
        {
            HttpStatusCode.Unauthorized =>
                $"401 Unauthorized on {path}: the auth token expired or was rotated. " +
                "Copy a fresh TinderWeb/APIToken from tinder.com (DevTools → Application → Local Storage) into TINDER_AUTH_TOKEN.",
            HttpStatusCode.Forbidden =>
                $"403 Forbidden on {path}: Tinder rejected the request (CAPTCHA, flagged traffic or premium feature). " +
                "Open tinder.com in the browser, resolve any challenge, and pause the bot.",
            HttpStatusCode.TooManyRequests =>
                $"429 Too Many Requests on {path} after retries: slow down (increase the TINDER_DELAY_* values).",
            _ => $"HTTP {status} on {path}: {Truncate(ex.Content)}"
        };

        return new TinderApiException(ex.StatusCode, message, ex);
    }

    private static string Truncate(string? content) =>
        string.IsNullOrEmpty(content) ? "(empty body)" : content.Length <= 300 ? content : content[..300] + "…";
}
