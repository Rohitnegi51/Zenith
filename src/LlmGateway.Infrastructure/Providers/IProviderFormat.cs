using LlmGateway.Application.Chat;

namespace LlmGateway.Infrastructure.Providers;

// The parts of a provider call that differ between API formats; retries, timeouts and errors are shared.
public interface IProviderFormat
{
    // Added to the plan's BaseUrl, e.g. "/chat/completions".
    string Path { get; }

    // The provider's request body; the request already holds the plan's real model name.
    string BuildBody(ChatRequest request);

    // Adds the headers this format needs: the provider key (null when the plan needs none) and any fixed ones.
    void AddHeaders(HttpRequestMessage message, string? apiKey);

    // Turns a successful answer into the OpenAI format the app expects, and reads its token counts.
    (string OpenAiJson, int InputTokens, int OutputTokens) ReadAnswer(string json);
}
