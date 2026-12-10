using System.Text.Json.Serialization;

namespace LlmGateway.Application.Chat;

// OpenAI-format request body; "model" is a route name the gateway swaps for a real model.
public sealed class ChatRequest
{
    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;

    [JsonPropertyName("messages")]
    public List<ChatMessage> Messages { get; set; } = new();

    // Only temperature 0 requests are cached.
    [JsonPropertyName("temperature")]
    public double? Temperature { get; set; }

    [JsonPropertyName("max_tokens")]
    public int? MaxTokens { get; set; }

    // Word-by-word streaming isn't supported; read only so the controller can refuse it (never sent on).
    [JsonPropertyName("stream")]
    public bool? Stream { get; set; }

    // Same request with the plan's real model name.
    public ChatRequest ForModel(string model) => new()
    {
        Model = model,
        Messages = Messages,
        Temperature = Temperature,
        MaxTokens = MaxTokens
    };
}

public sealed class ChatMessage
{
    // "system", "user" or "assistant".
    [JsonPropertyName("role")]
    public string Role { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;
}
