using LlmGateway.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace LlmGateway.Infrastructure.Persistence;

// Customer budgets with atomic SQL: the check and the change are ONE statement, so two requests
// can't both spend the last ₹10. PostgreSQL locks the row; the second request waits, then re-checks.
public sealed class BudgetStore : IBudgetStore
{
    private readonly GatewayDbContext _db;

    public BudgetStore(GatewayDbContext db) => _db = db;

    public async Task<bool> TryReserveAsync(Guid tenantId, DateOnly periodStart, decimal amount, decimal limit, CancellationToken ct)
    {
        // First request of the period: create the row. If it already exists, do nothing.
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenant_budget (tenant_id, period_start, spent, reserved)
            VALUES ({tenantId}, {periodStart}, 0, 0)
            ON CONFLICT (tenant_id, period_start) DO NOTHING
            """, ct);

        // Check and reserve in one statement: 1 row changed = reserved, 0 rows = doesn't fit.
        var rows = await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE tenant_budget
            SET    reserved = reserved + {amount}
            WHERE  tenant_id = {tenantId}
              AND  period_start = {periodStart}
              AND  spent + reserved + {amount} <= {limit}
            """, ct);

        return rows == 1;
    }

    public async Task SettleAsync(Guid tenantId, DateOnly periodStart, decimal reserved, decimal actual, CancellationToken ct)
    {
        // The arithmetic runs inside PostgreSQL on the current row, so two settles can't lose each other's change.
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE tenant_budget
            SET    reserved = reserved - {reserved},
                   spent    = spent + {actual}
            WHERE  tenant_id = {tenantId}
              AND  period_start = {periodStart}
            """, ct);
    }
}
