using System.Text.Json;
using LlmGateway.Domain.Enums;

namespace LlmGateway.Application.Chat;

// What the gateway sends back: status, JSON body, and facts for headers.
public sealed record GatewayResult(
    int StatusCode,
    string Body,
    CallOutcome Outcome,
    string? PlanName = null,
    int InputTokens = 0,
    int OutputTokens = 0,
    decimal MarginalCost = 0,
    int? RetryAfterSeconds = null)
{
    public static GatewayResult Success(string body, CallOutcome outcome, string? planName, int input, int output, decimal cost)
        => new(200, body, outcome, planName, input, output, cost);

    public static GatewayResult Error(int status, string message, string type, CallOutcome outcome, int? retryAfterSeconds = null)
        => new(status, ErrorJson(message, type), outcome, RetryAfterSeconds: retryAfterSeconds);

    // Same error shape as OpenAI, so OpenAI client libraries can read it.
    public static string ErrorJson(string message, string type)
        => JsonSerializer.Serialize(new { error = new { message, type } });
}
