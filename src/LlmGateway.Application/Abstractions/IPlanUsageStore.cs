namespace LlmGateway.Application.Abstractions;

// A plan's tokens for one month: the same reserve-then-settle idea as IBudgetStore, counted in tokens.
public interface IPlanUsageStore
{
    // Reserve tokens only if used + reserved + tokens still fits under the allowance (monthly allowance plans).
    Task<bool> TryReserveAsync(Guid planId, DateOnly month, long tokens, long allowance, CancellationToken ct);

    // Reserve with no limit check (pay-per-token, reserved capacity, overage): tracked for the report.
    Task ReserveAsync(Guid planId, DateOnly month, long tokens, CancellationToken ct);

    // Move `reserved` out of "reserved" and add `actual` to "used"; actual = 0 just gives the room back.
    Task SettleAsync(Guid planId, DateOnly month, long reserved, long actual, CancellationToken ct);
}
