using LlmGateway.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace LlmGateway.Infrastructure.Persistence;

// A plan's monthly tokens with atomic SQL: same shape as BudgetStore, one row per plan per month.
public sealed class PlanUsageStore : IPlanUsageStore
{
    private readonly GatewayDbContext _db;

    public PlanUsageStore(GatewayDbContext db) => _db = db;

    public async Task<bool> TryReserveAsync(Guid planId, DateOnly month, long tokens, long allowance, CancellationToken ct)
    {
        await EnsureRowAsync(planId, month, ct);

        // Check and reserve in one statement: 1 row changed = reserved, 0 rows = the allowance is full.
        var rows = await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE plan_usage
            SET    tokens_reserved = tokens_reserved + {tokens}
            WHERE  provider_plan_id = {planId}
              AND  month = {month}
              AND  tokens_used + tokens_reserved + {tokens} <= {allowance}
            """, ct);

        return rows == 1;
    }

    public async Task ReserveAsync(Guid planId, DateOnly month, long tokens, CancellationToken ct)
    {
        await EnsureRowAsync(planId, month, ct);

        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE plan_usage
            SET    tokens_reserved = tokens_reserved + {tokens}
            WHERE  provider_plan_id = {planId}
              AND  month = {month}
            """, ct);
    }

    public async Task SettleAsync(Guid planId, DateOnly month, long reserved, long actual, CancellationToken ct)
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE plan_usage
            SET    tokens_reserved = tokens_reserved - {reserved},
                   tokens_used     = tokens_used + {actual}
            WHERE  provider_plan_id = {planId}
              AND  month = {month}
            """, ct);
    }

    // First request of the month creates the plan's row; if it's already there, do nothing.
    private Task EnsureRowAsync(Guid planId, DateOnly month, CancellationToken ct)
        => _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO plan_usage (provider_plan_id, month, tokens_used, tokens_reserved)
            VALUES ({planId}, {month}, 0, 0)
            ON CONFLICT (provider_plan_id, month) DO NOTHING
            """, ct);
}
