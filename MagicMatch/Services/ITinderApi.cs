using MagicMatch.Models;
using Refit;

namespace MagicMatch.Services;

/// <summary>
/// Tinder web API (api.gotinder.com) as used by the current web client.
/// Reference: https://github.com/bahriy-dev/tinder-api-docs (2026).
/// </summary>
public interface ITinderApi
{
    [Get("/v2/recs/core")]
    Task<RecsCoreResponse> GetRecsCoreAsync(
        [Query, AliasAs("locale")] string locale,
        [Query, AliasAs("duos")] int duos = 0,
        CancellationToken cancellationToken = default);

    [Post("/like/{userId}")]
    Task<LikeResponse> LikeAsync(
        [AliasAs("userId")] string userId,
        [Body] LikeRequest request,
        [Query, AliasAs("locale")] string locale,
        CancellationToken cancellationToken = default);

    /// <summary>Current clients swipe left with a GET and the card's s_number in the query.</summary>
    [Get("/pass/{userId}")]
    Task<PassResponse> PassAsync(
        [AliasAs("userId")] string userId,
        [Query, AliasAs("s_number")] long sNumber,
        [Query, AliasAs("locale")] string locale,
        CancellationToken cancellationToken = default);

    /// <summary>Older (2023) form of pass, kept as a fallback.</summary>
    [Post("/pass/{userId}")]
    Task<PassResponse> PassLegacyAsync(
        [AliasAs("userId")] string userId,
        [Query, AliasAs("s_number")] long sNumber,
        [Query, AliasAs("locale")] string locale,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// "Likes You" (Gold): people who already liked you. Read as raw JSON because the
    /// shape is not publicly documented; parsed defensively in <see cref="TinderApiService"/>.
    /// </summary>
    [Get("/v2/fast-match")]
    Task<string> GetLikesYouRawAsync(
        [Query, AliasAs("locale")] string locale,
        [Query, AliasAs("count")] int count,
        [Query, AliasAs("page_token")] string? pageToken,
        CancellationToken cancellationToken = default);

    /// <summary><c>message=0</c> lists new matches with no messages; <c>message=1</c> lists conversations.</summary>
    [Get("/v2/matches")]
    Task<MatchesResponse> GetMatchesAsync(
        [Query, AliasAs("locale")] string locale,
        [Query, AliasAs("count")] int count,
        [Query, AliasAs("message")] int message,
        CancellationToken cancellationToken = default);

    [Post("/user/matches/{matchId}")]
    Task<SendMessageResponse> SendMessageAsync(
        [AliasAs("matchId")] string matchId,
        [Body] SendMessageRequest request,
        [Query, AliasAs("locale")] string locale,
        CancellationToken cancellationToken = default);
}
