using LlmGateway.Domain.Enums;

namespace LlmGateway.Domain.Entities;

// The ledger: one row per attempt to answer one request.
public sealed class LlmCall
{
    public Guid Id { get; set; }

    // Groups all attempts of one request.
    public Guid RequestId { get; set; }

    public Guid TenantId { get; set; }
    public string RouteName { get; set; } = string.Empty;

    // Null when no provider was called (cache hit, budget blocked...).
    public Guid? ProviderPlanId { get; set; }

    public int AttemptNo { get; set; }
    public CallOutcome Outcome { get; set; }
    public int? HttpStatus { get; set; }

    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }

    // Extra money this call caused; 0 inside a prepaid plan or for cache hits.
    public decimal MarginalCost { get; set; }

    // For cache hits and coalesced answers: the money not paid again.
    public decimal SavedCost { get; set; }

    // An earlier plan in the route was skipped (full, broken or failed).
    public bool SpilledOver { get; set; }

    // Charged the overage price because the monthly allowance was used up.
    public bool Overage { get; set; }

    public int LatencyMs { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
