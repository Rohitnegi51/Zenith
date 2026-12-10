using LlmGateway.Application.Abstractions;
using LlmGateway.Application.Chat;
using LlmGateway.Domain.Entities;
using LlmGateway.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace LlmGateway.Application.Reports;

// One customer's numbers for a time range.
public sealed record TenantReportRow(
    Guid TenantId,
    string Name,
    int Requests,
    int ProviderAnswers,
    int CacheHits,
    int Coalesced,
    int BudgetBlocked,
    int CapacityFull,
    int Failed,
    decimal MarginalCost,
    decimal SavedCost,
    long TokensSaved);

// One plan's numbers for a month.
public sealed record PlanReportRow(
    Guid PlanId,
    string Name,
    BillingType BillingType,
    string BreakerState,
    long TokensUsed,
    long? TokensPaidFor,
    decimal? UsagePercent,
    decimal MonthlyFee,
    decimal MarginalCost,
    decimal OverageCost,
    int Answers,
    int SpilledOverAnswers,
    decimal? EffectiveCostPer1M);

public sealed record GatewayReport(
    DateOnly Month,
    decimal TotalMarginalCost,
    decimal TotalSavedCost,
    decimal CallsSavedPercent,
    int BudgetOverspends,
    IReadOnlyList<TenantReportRow> Tenants,
    IReadOnlyList<PlanReportRow> Plans);

public sealed record TenantUsage(
    TenantReportRow Totals,
    BudgetUnit BudgetUnit,
    BudgetPeriod BudgetPeriod,
    decimal BudgetLimit,
    decimal SpentThisPeriod,
    decimal ReservedNow);

// Reads the ledger and turns it into the numbers on /admin/report and /v1/usage. Read-only: it changes nothing.
public sealed class ReportService
{
    private readonly IGatewayDbContext _db;
    private readonly TimeProvider _clock;

    public ReportService(IGatewayDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    // A customer's own numbers (for GET /v1/usage).
    public async Task<TenantUsage> GetTenantUsageAsync(Tenant tenant, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var rows = await TenantRowsAsync(from, to, tenant.Id, ct);
        var totals = rows.SingleOrDefault()
            ?? new TenantReportRow(tenant.Id, tenant.Name, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        var periodStart = BudgetPeriods.Start(tenant.BudgetPeriod, DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime));
        var budget = await _db.TenantBudgets.AsNoTracking()
            .FirstOrDefaultAsync(b => b.TenantId == tenant.Id && b.PeriodStart == periodStart, ct);

        return new TenantUsage(totals, tenant.BudgetUnit, tenant.BudgetPeriod, tenant.BudgetLimit,
            budget?.Spent ?? 0, budget?.Reserved ?? 0);
    }

    private async Task<List<TenantReportRow>> TenantRowsAsync(DateTimeOffset from, DateTimeOffset to, Guid? tenantId, CancellationToken ct)
    {
        var query = _db.LlmCalls.Where(c => c.CreatedAt >= from && c.CreatedAt < to);
        if (tenantId is not null)
        {
            query = query.Where(c => c.TenantId == tenantId);
        }

        // One SQL GROUP BY: PostgreSQL does the counting, one small row per tenant comes back.
        var stats = await query
            .GroupBy(c => c.TenantId)
            .Select(g => new
            {
                TenantId = g.Key,
                Requests = g.Select(c => c.RequestId).Distinct().Count(), // a retried request has several rows but counts once
                Ok = g.Count(c => c.Outcome == CallOutcome.Ok),
                CacheHits = g.Count(c => c.Outcome == CallOutcome.CacheHit),
                Coalesced = g.Count(c => c.Outcome == CallOutcome.Coalesced),
                BudgetBlocked = g.Count(c => c.Outcome == CallOutcome.BudgetBlocked),
                CapacityFull = g.Count(c => c.Outcome == CallOutcome.CapacityFull),
                Failed = g.Count(c => c.Outcome == CallOutcome.Failed),
                MarginalCost = g.Sum(c => c.MarginalCost),
                SavedCost = g.Sum(c => c.SavedCost),
                TokensSaved = g.Sum(c => c.Outcome == CallOutcome.CacheHit || c.Outcome == CallOutcome.Coalesced
                    ? (long)c.InputTokens + c.OutputTokens
                    : 0L)
            })
            .ToListAsync(ct);

        var ids = stats.Select(s => s.TenantId).ToList();
        var names = await _db.Tenants.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);

        return stats
            .Select(s => new TenantReportRow(
                s.TenantId, names.GetValueOrDefault(s.TenantId, "?"), s.Requests, s.Ok, s.CacheHits, s.Coalesced,
                s.BudgetBlocked, s.CapacityFull, s.Failed, s.MarginalCost, s.SavedCost, s.TokensSaved))
            .OrderBy(r => r.Name)
            .ToList();
    }
}
