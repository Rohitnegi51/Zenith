using LlmGateway.Domain.Enums;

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
