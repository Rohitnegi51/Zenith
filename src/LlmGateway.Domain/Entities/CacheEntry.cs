namespace LlmGateway.Domain.Entities;

// One saved answer; the key includes the tenant so one customer never gets another's answer.
public sealed class CacheEntry
{
    public string Key { get; set; } = string.Empty;
    public Guid TenantId { get; set; }

    // The provider's answer exactly as returned.
    public string ResponseJson { get; set; } = string.Empty;

    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }

    // What the original call cost; each hit saves this much.
    public decimal OriginalCost { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
