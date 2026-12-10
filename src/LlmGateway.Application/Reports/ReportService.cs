using LlmGateway.Application.Abstractions;
using LlmGateway.Application.Chat;
using LlmGateway.Application.Routing;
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
    private readonly PlanCircuitBreakers _breakers;
    private readonly TimeProvider _clock;

    public ReportService(IGatewayDbContext db, PlanCircuitBreakers breakers, TimeProvider clock)
    {
        _db = db;
        _breakers = breakers;
        _clock = clock;
    }

    public async Task<GatewayReport> GetReportAsync(DateOnly anyDayInMonth, CancellationToken ct)
    {
        var month = BudgetPeriods.Start(BudgetPeriod.Month, anyDayInMonth);
        var nextMonth = month.AddMonths(1);
        var from = ToUtc(month);
        var to = ToUtc(nextMonth);

        var tenants = await TenantRowsAsync(from, to, tenantId: null, ct);

        // Per plan, from the ledger. Only provider answers (Ok) carry cost.
        var planStats = await _db.LlmCalls
            .Where(c => c.CreatedAt >= from && c.CreatedAt < to && c.ProviderPlanId != null)
            .GroupBy(c => c.ProviderPlanId!.Value)
            .Select(g => new
            {
                PlanId = g.Key,
                Answers = g.Count(c => c.Outcome == CallOutcome.Ok),
                Spilled = g.Count(c => c.Outcome == CallOutcome.Ok && c.SpilledOver),
                MarginalCost = g.Sum(c => c.MarginalCost),
                OverageCost = g.Sum(c => c.Overage ? c.MarginalCost : 0m)
            })
            .ToDictionaryAsync(x => x.PlanId, ct);

        var usage = await _db.PlanUsages
            .Where(u => u.Month == month)
            .ToDictionaryAsync(u => u.ProviderPlanId, u => u.TokensUsed, ct);

        var minutesInMonth = (long)(nextMonth.DayNumber - month.DayNumber) * 24 * 60;
        var plans = await _db.ProviderPlans.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var planRows = plans.Select(p =>
        {
            planStats.TryGetValue(p.Id, out var s);
            usage.TryGetValue(p.Id, out var used);

            // What the monthly fee pays for, in tokens.
            long? paidFor = p.BillingType switch
            {
                BillingType.MonthlyAllowance => p.MonthlyTokenAllowance,
                BillingType.ReservedCapacity => p.TokensPerMinute * minutesInMonth,
                _ => null
            };
            decimal? usagePercent = paidFor is > 0 ? Math.Round(used * 100m / paidFor.Value, 2) : null;

            // Effective cost: everything this plan cost this month, per 1M tokens it actually served.
            var marginal = s?.MarginalCost ?? 0m;
            decimal? effective = used > 0 ? Math.Round((p.MonthlyFee + marginal) * 1_000_000m / used, 4) : null;

            return new PlanReportRow(
                p.Id, p.Name, p.BillingType, _breakers.StateOf(p.Id),
                used, paidFor, usagePercent, p.MonthlyFee, marginal, s?.OverageCost ?? 0m,
                s?.Answers ?? 0, s?.Spilled ?? 0, effective);
        }).ToList();

        // Must be 0. Above 0 means a budget race bug (lesson 05) or a token estimate that guessed too low.
        var overspends = await _db.TenantBudgets
            .Where(b => b.PeriodStart >= month && b.PeriodStart < nextMonth)
            .Join(_db.Tenants, b => b.TenantId, t => t.Id, (b, t) => new { b.Spent, t.BudgetLimit })
            .CountAsync(x => x.Spent > x.BudgetLimit, ct);

        var answered = tenants.Sum(t => t.ProviderAnswers + t.CacheHits + t.Coalesced);
        var saved = tenants.Sum(t => t.CacheHits + t.Coalesced);

        return new GatewayReport(
            month,
            tenants.Sum(t => t.MarginalCost),
            tenants.Sum(t => t.SavedCost),
            answered == 0 ? 0 : Math.Round(saved * 100m / answered, 2),
            overspends,
            tenants,
            planRows);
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

    private static DateTimeOffset ToUtc(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
