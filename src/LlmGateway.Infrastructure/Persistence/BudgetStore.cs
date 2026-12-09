using LlmGateway.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace LlmGateway.Infrastructure.Persistence;

// FIRST TRY (has a race bug on purpose): read the row, check in C#, save.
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

        // 1. Read
        var budget = await _db.TenantBudgets
            .FirstAsync(b => b.TenantId == tenantId && b.PeriodStart == periodStart, ct);

        // 2. Check (in C#)
        if (budget.Spent + budget.Reserved + amount > limit)
        {
            return false;
        }

        // 3. Write
        budget.Reserved += amount;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task SettleAsync(Guid tenantId, DateOnly periodStart, decimal reserved, decimal actual, CancellationToken ct)
    {
        var budget = await _db.TenantBudgets
            .FirstAsync(b => b.TenantId == tenantId && b.PeriodStart == periodStart, ct);

        budget.Reserved -= reserved;
        budget.Spent += actual;
        await _db.SaveChangesAsync(ct);
    }
}
