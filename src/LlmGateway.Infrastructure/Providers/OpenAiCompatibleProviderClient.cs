using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LlmGateway.Application;
using LlmGateway.Application.Abstractions;
using LlmGateway.Application.Chat;
using LlmGateway.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Retry;
using Polly.Timeout;

namespace LlmGateway.Infrastructure.Providers;

// Calls any provider that speaks the OpenAI chat format, with retry and a per-attempt timeout (Polly).
public sealed class OpenAiCompatibleProviderClient : IProviderClient
{
    public const string HttpClientName = "llm";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull // don't send "temperature": null
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly GatewayOptions _options;
    private readonly ResiliencePipeline<HttpResponseMessage> _pipeline;

    public OpenAiCompatibleProviderClient(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        IOptions<GatewayOptions> options)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _options = options.Value;
        _pipeline = BuildPipeline(_options); // built once; this class is a singleton
    }

    public async Task<ProviderCallResult> CallAsync(ProviderPlan plan, ChatRequest request, CancellationToken ct)
    {
        var attempts = new List<ProviderAttempt>();
        var http = _httpClientFactory.CreateClient(HttpClientName);
        var url = plan.BaseUrl.TrimEnd('/') + "/chat/completions";
        var body = JsonSerializer.Serialize(request, JsonOptions);
        var apiKey = plan.ApiKeySetting is null ? null : _configuration[plan.ApiKeySetting];

        HttpResponseMessage response;
        try
        {
            // Polly calls this lambda once per attempt.
            response = await _pipeline.ExecuteAsync(async token =>
            {
                // A request message can be sent only once, so each attempt builds a new one.
                using var message = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrEmpty(apiKey))
                {
                    message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                }

                var stopwatch = Stopwatch.StartNew();
                try
                {
                    // token (not ct) also fires when this attempt's timeout runs out.
                    var result = await http.SendAsync(message, token);
                    attempts.Add(new ProviderAttempt((int)result.StatusCode, (int)stopwatch.ElapsedMilliseconds,
                        result.IsSuccessStatusCode ? null : $"HTTP {(int)result.StatusCode}"));
                    return result;
                }
                catch (Exception ex)
                {
                    attempts.Add(new ProviderAttempt(0, (int)stopwatch.ElapsedMilliseconds, ex is OperationCanceledException ? "Timed out" : ex.Message));
                    throw;
                }
            }, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException)
        {
            // Every attempt failed without a response (provider down, timeouts); an app hang-up still goes up.
            return new ProviderCallResult { Attempts = attempts, Success = false, FinalStatus = 0, Error = attempts[^1].Error ?? ex.Message };
        }

        using (response)
        {
            var json = await response.Content.ReadAsStringAsync(CancellationToken.None);
            var status = (int)response.StatusCode;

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
                Error = status == 429 && response.Headers.RetryAfter is null
                    ? "HTTP 429 without retry-after (spend cap or quota used up): not retried"
                    : $"HTTP {status}"
            };
        }
    }

    // Retry is the outer strategy and timeout the inner one, so each attempt gets its own time limit.
    private static ResiliencePipeline<HttpResponseMessage> BuildPipeline(GatewayOptions options)
        => new ResiliencePipelineBuilder<HttpResponseMessage>()
            .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = Math.Max(0, options.RetryCount),
                BackoffType = DelayBackoffType.Exponential, // 500 ms, 1 s, 2 s ...
                UseJitter = true,                           // a little randomness so callers don't retry in lockstep
                Delay = TimeSpan.FromMilliseconds(options.RetryBaseDelayMs),
                ShouldHandle = args => ValueTask.FromResult(ShouldRetry(args.Outcome)),
                DelayGenerator = args => ValueTask.FromResult(RetryAfter(args.Outcome, options))
            })
            .AddTimeout(TimeSpan.FromSeconds(options.AttemptTimeoutSeconds))
            .Build();

    // Which failures are temporary and worth another try?
    private static bool ShouldRetry(Outcome<HttpResponseMessage> outcome)
    {
        if (outcome.Exception is HttpRequestException or TimeoutRejectedException)
        {
            return true; // no connection, or the attempt timed out
        }

        if (outcome.Result is not { } response)
        {
            return false;
        }

        return (int)response.StatusCode switch
        {
            429 => response.Headers.RetryAfter is not null, // with retry-after = rate limit; without = spend cap, don't retry
            529 => true,                                    // Anthropic: overloaded
            500 or 502 or 503 or 504 => true,
            _ => false
        };
    }

    // Wait as long as the provider's retry-after says (capped); null = use the normal backoff.
    private static TimeSpan? RetryAfter(Outcome<HttpResponseMessage> outcome, GatewayOptions options)
    {
        var retryAfter = outcome.Result?.Headers.RetryAfter;
        TimeSpan? wait = retryAfter?.Delta
            ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);

        if (wait is null)
        {
            return null;
        }

        var max = TimeSpan.FromSeconds(options.MaxRetryAfterSeconds);
        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait > max ? max : wait;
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
