using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LlmGateway.Application.Chat;

namespace LlmGateway.Infrastructure.Providers;

// OpenAI chat format (OpenAI, Ollama, and most others): the app's request goes out almost as it came in.
public sealed class OpenAiFormat : IProviderFormat
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull // don't send "temperature": null
    };

    public string Path => "/chat/completions";

    public string BuildBody(ChatRequest request) => JsonSerializer.Serialize(request, JsonOptions);

    public void AddHeaders(HttpRequestMessage message, string? apiKey)
    {
        if (!string.IsNullOrEmpty(apiKey))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
    }

    // Already the app's format: pass it on unchanged.
    public (string OpenAiJson, int InputTokens, int OutputTokens) ReadAnswer(string json)
    {
        var (input, output) = ReadUsage(json);
        return (json, input, output);
    }

    // Reads usage.prompt_tokens and usage.completion_tokens; (0, 0) if missing or broken.
    private static (int Input, int Output) ReadUsage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("usage", out var usage))
            {
                return (0, 0);
            }

            var input = usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt32(out var pi) ? pi : 0;
            var output = usage.TryGetProperty("completion_tokens", out var c) && c.TryGetInt32(out var ci) ? ci : 0;
            return (input, output);
        }
        catch (JsonException)
        {
            return (0, 0);
        }
    }
}
