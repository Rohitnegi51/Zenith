using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LlmGateway.Application.Abstractions;
using LlmGateway.Application.Chat;
using LlmGateway.Domain.Entities;
using Microsoft.Extensions.Configuration;

namespace LlmGateway.Infrastructure.Providers;

// Calls any provider that speaks the OpenAI chat format (Ollama, OpenAI, the fake provider).
public sealed class OpenAiCompatibleProviderClient : IProviderClient
{
    public const string HttpClientName = "llm";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull // don't send "temperature": null
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;

    public OpenAiCompatibleProviderClient(IHttpClientFactory httpClientFactory, IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
    }

    public async Task<ProviderCallResult> CallAsync(ProviderPlan plan, ChatRequest request, CancellationToken ct)
    {
        var http = _httpClientFactory.CreateClient(HttpClientName);
        var url = plan.BaseUrl.TrimEnd('/') + "/chat/completions";
        var body = JsonSerializer.Serialize(request, JsonOptions);
        var apiKey = plan.ApiKeySetting is null ? null : _configuration[plan.ApiKeySetting];

        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(apiKey))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        var stopwatch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(message, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            // No response: provider down or HttpClient timed out (if the app hung up, the exception goes up instead).
            var error = ex is TaskCanceledException ? "Timed out" : ex.Message;
            return new ProviderCallResult
            {
                Attempts = new List<ProviderAttempt> { new(0, (int)stopwatch.ElapsedMilliseconds, error) },
                Success = false, FinalStatus = 0, Error = error
            };
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            var attempts = new List<ProviderAttempt>
            {
                new(status, (int)stopwatch.ElapsedMilliseconds, response.IsSuccessStatusCode ? null : $"HTTP {status}")
            };
            var json = await response.Content.ReadAsStringAsync(CancellationToken.None);

            if (response.IsSuccessStatusCode)
            {
                var (input, output) = ReadUsage(json);
                return new ProviderCallResult
                {
                    Attempts = attempts, Success = true, ResponseJson = json, FinalStatus = status,
                    InputTokens = input, OutputTokens = output
                };
            }

            var isCallerError = status is >= 400 and < 500 && status != 429;
            return new ProviderCallResult
            {
                Attempts = attempts, Success = false, ResponseJson = json, FinalStatus = status,
                IsCallerError = isCallerError,
                Error = $"HTTP {status}"
            };
        }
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
