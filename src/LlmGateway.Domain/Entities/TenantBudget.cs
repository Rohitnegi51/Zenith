namespace LlmGateway.Domain.Entities;

// One customer's usage for one period; one row per (TenantId, PeriodStart).
public sealed class TenantBudget
{
    public Guid TenantId { get; set; }

    // Today for a daily budget, the 1st of the month for a monthly one.
    public DateOnly PeriodStart { get; set; }

    // Used by finished calls.
    public decimal Spent { get; set; }

    // Held back for calls still running (their worst case).
    public decimal Reserved { get; set; }
}
