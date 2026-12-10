using LlmGateway.Application;
using LlmGateway.Application.Chat;
using LlmGateway.Application.Reports;
using LlmGateway.Application.Tenants;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LlmGateway.Api.Controllers;

// The endpoint apps call; auth is "Authorization: Bearer <api key>", like OpenAI.
[ApiController]
[Route("v1")]
public sealed class ChatController : ControllerBase
{
    private readonly TenantAuthenticator _authenticator;
    private readonly ChatGateway _gateway;
    private readonly ReportService _reports;
    private readonly GatewayOptions _options;

    public ChatController(TenantAuthenticator authenticator, ChatGateway gateway, ReportService reports, IOptions<GatewayOptions> options)
    {
        _authenticator = authenticator;
        _gateway = gateway;
        _reports = reports;
        _options = options.Value;
    }

    [HttpPost("chat/completions")]
    public async Task<IActionResult> ChatCompletions([FromBody] ChatRequest request, CancellationToken ct)
    {
        // Step 1: who is calling?
        var tenant = await _authenticator.FindByApiKeyAsync(ReadBearerToken(), ct);
        if (tenant is null)
        {
            return Error(401, "Missing or unknown API key.", "invalid_api_key");
        }

        if (string.IsNullOrWhiteSpace(request.Model)) return Error(400, "'model' (the route name) is required.", "invalid_request");
        if (request.Messages.Count == 0) return Error(400, "'messages' must not be empty.", "invalid_request");
        if (request.MaxTokens is < 1 || request.MaxTokens > _options.MaxAllowedMaxTokens)
            return Error(400, $"'max_tokens' must be between 1 and {_options.MaxAllowedMaxTokens}.", "invalid_request");
        // Without this, the app's library waits for word-by-word chunks, gets none, and the call was still paid for.
        if (request.Stream == true)
            return Error(400, "Streaming is not supported; send \"stream\": false or leave it out.", "streaming_not_supported");

        var result = await _gateway.HandleAsync(tenant, request, ct);

        // Headers that show what the gateway did.
        Response.Headers["X-Gateway-Outcome"] = result.Outcome.ToString();
        if (result.PlanName is not null) Response.Headers["X-Gateway-Plan"] = result.PlanName;
        if (result.RetryAfterSeconds is int seconds) Response.Headers.RetryAfter = seconds.ToString();

        // ContentResult because the body is already JSON text.
        return new ContentResult { StatusCode = result.StatusCode, Content = result.Body, ContentType = "application/json" };
    }

    // The caller's own usage; the tenant comes from the API key, never the query. Default range: this month so far.
    [HttpGet("usage")]
    public async Task<IActionResult> Usage([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct)
    {
        var tenant = await _authenticator.FindByApiKeyAsync(ReadBearerToken(), ct);
        if (tenant is null)
        {
            return Error(401, "Missing or unknown API key.", "invalid_api_key");
        }

        var now = DateTimeOffset.UtcNow;
        var start = from ?? new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        return Ok(await _reports.GetTenantUsageAsync(tenant, start, to ?? now.AddMinutes(1), ct)); // +1 min: includes a call made this second
    }

    private string? ReadBearerToken()
    {
        var header = Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }

    private static ContentResult Error(int status, string message, string type)
        => new() { StatusCode = status, Content = GatewayResult.ErrorJson(message, type), ContentType = "application/json" };
}
