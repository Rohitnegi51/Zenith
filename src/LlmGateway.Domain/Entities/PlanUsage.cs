namespace LlmGateway.Domain.Entities;

// One plan's tokens for one month; one row per (ProviderPlanId, Month).
public sealed class PlanUsage
{
    public Guid ProviderPlanId { get; set; }

    // The 1st day of the month.
    public DateOnly Month { get; set; }

    public long TokensUsed { get; set; }
    public long TokensReserved { get; set; }
}
