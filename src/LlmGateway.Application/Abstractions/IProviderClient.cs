using LlmGateway.Application.Chat;
using LlmGateway.Domain.Entities;

namespace LlmGateway.Application.Abstractions;

// Calls one plan's provider.
public interface IProviderClient
{
    Task<ProviderCallResult> CallAsync(ProviderPlan plan, ChatRequest request, CancellationToken ct);
}

// One HTTP attempt.
public sealed record ProviderAttempt(int HttpStatus, int LatencyMs, string? Error);

// Result of calling one plan, after all its attempts.
public sealed class ProviderCallResult
{
    // Every attempt in order; the last one decided the result.
    public required IReadOnlyList<ProviderAttempt> Attempts { get; init; }

    public bool Success { get; init; }

    // The answer on success, the error body on failure.
    public string? ResponseJson { get; init; }

    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }

    // Status of the last attempt; 0 = no response (timeout, network error).
    public int FinalStatus { get; init; }

    public string? Error { get; init; }

    // 4xx other than 429: the request itself is wrong, so no fallback.
    public bool IsCallerError { get; init; }
}
