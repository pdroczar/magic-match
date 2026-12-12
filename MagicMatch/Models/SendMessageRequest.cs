using System.Text.Json.Serialization;

namespace MagicMatch.Models;

/// <summary>Body of <c>POST /user/matches/{matchId}</c>. Current clients send only the message.</summary>
public class SendMessageRequest
{
    [JsonPropertyName("message")]
    public string? Message { get; set; }
}
