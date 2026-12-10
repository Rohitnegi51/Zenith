using System.Text.Json;
using System.Text.Json.Nodes;
using LlmGateway.Application.Chat;

namespace LlmGateway.Infrastructure.Providers;

// Anthropic Messages format: the app's OpenAI request is translated on the way out, the answer on the way back.
public sealed class AnthropicFormat : IProviderFormat
{
    // Sent with every call. This version refuses "temperature" (400), so it is never sent.
    public const string ApiVersion = "2026-10-21";

    public string Path => "/messages";

    public string BuildBody(ChatRequest request)
    {
        // Anthropic takes the instructions as one top-level "system" field, not as a message.
        var system = string.Join("\n\n", request.Messages.Where(m => m.Role == "system").Select(m => m.Content));
        var messages = request.Messages
            .Where(m => m.Role != "system")
            .Select(m => (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Content })
            .ToArray();

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = request.MaxTokens, // required here; ChatGateway always fills it in
            ["messages"] = new JsonArray(messages)
        };
        if (system.Length > 0)
        {
            body["system"] = system;
        }

        return body.ToJsonString();
    }

    public void AddHeaders(HttpRequestMessage message, string? apiKey)
    {
        message.Headers.Add("anthropic-version", ApiVersion);
        if (!string.IsNullOrEmpty(apiKey))
        {
            message.Headers.Add("x-api-key", apiKey);
        }
    }

    public (string OpenAiJson, int InputTokens, int OutputTokens) ReadAnswer(string json)
    {
        // Not an answer we can read: the client turns this exception into a failed call.
        var answer = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("The answer is not a JSON object.");
        var blocks = answer["content"] as JsonArray ?? throw new JsonException("The answer has no \"content\" list.");

        // The text can come in several blocks; other block types (tool calls, ...) aren't supported.
        var text = string.Concat(blocks.Where(b => Text(b?["type"]) == "text").Select(b => Text(b?["text"])));

        // input_tokens leaves out tokens read from or written to Anthropic's own cache; they are still paid for.
        var usage = answer["usage"];
        var input = Int(usage?["input_tokens"]) + Int(usage?["cache_creation_input_tokens"]) + Int(usage?["cache_read_input_tokens"]);
        var output = Int(usage?["output_tokens"]);

        var openAi = new JsonObject
        {
            ["id"] = Text(answer["id"]),
            ["object"] = "chat.completion",
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["model"] = Text(answer["model"]),
            ["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0,
                ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = text },
                ["finish_reason"] = FinishReason(Text(answer["stop_reason"]))
            }),
            ["usage"] = new JsonObject { ["prompt_tokens"] = input, ["completion_tokens"] = output, ["total_tokens"] = input + output }
        };
        return (openAi.ToJsonString(), input, output);
    }

    // Anthropic's stop_reason in OpenAI's words.
    private static string FinishReason(string? stopReason) => stopReason switch
    {
        "max_tokens" or "model_context_window_exceeded" => "length",
        "refusal" => "content_filter",
        "tool_use" => "tool_calls",
        _ => "stop" // end_turn, stop_sequence
    };

    // Read a value without throwing: null or 0 when it is missing or of another type.
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static int Int(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;
}
