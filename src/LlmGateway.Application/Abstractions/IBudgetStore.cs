namespace LlmGateway.Application.Abstractions;

// A customer's budget per period: reserve the worst case before a call, settle the real amount after it.
public interface IBudgetStore
{
    // Hold back amount if spent + reserved + amount still fits under limit; false (and no change) if it doesn't.
    Task<bool> TryReserveAsync(Guid tenantId, DateOnly periodStart, decimal amount, decimal limit, CancellationToken ct);

    // Take reserved back out of "reserved" and add actual to "spent"; actual = 0 just releases it.
    Task SettleAsync(Guid tenantId, DateOnly periodStart, decimal reserved, decimal actual, CancellationToken ct);
}
