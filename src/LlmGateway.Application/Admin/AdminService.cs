using LlmGateway.Application.Abstractions;
using LlmGateway.Application.Tenants;
using LlmGateway.Domain.Entities;
using LlmGateway.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace LlmGateway.Application.Admin;

public sealed record CreateTenantRequest(string Name, BudgetUnit BudgetUnit, BudgetPeriod BudgetPeriod, decimal BudgetLimit);

// The API key appears here once; it can't be shown again.
public sealed record CreateTenantResponse(Guid Id, string Name, string ApiKey);

public sealed record UpdateBudgetRequest(BudgetUnit BudgetUnit, BudgetPeriod BudgetPeriod, decimal BudgetLimit);

public sealed record PlanRequest(
    string Name,
    string BaseUrl,
    string Model,
    BillingType BillingType,
    decimal InputPricePer1M,
    decimal OutputPricePer1M,
    decimal MonthlyFee = 0,
    long? MonthlyTokenAllowance = null,
    bool OverageAllowed = false,
    int? TokensPerMinute = null,
    string? ApiKeySetting = null,
    ApiFormat ApiFormat = ApiFormat.OpenAi,
    bool Enabled = true);

// Plan ids in priority order: the first one is tried first.
public sealed record SetRouteRequest(List<Guid> PlanIds);

// Create customers, plans and routes for the /admin endpoints.
public sealed class AdminService
{
    private readonly IGatewayDbContext _db;
    private readonly TimeProvider _clock;

    public AdminService(IGatewayDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<CreateTenantResponse> CreateTenantAsync(CreateTenantRequest request, CancellationToken ct)
    {
        Require(!string.IsNullOrWhiteSpace(request.Name), "Name is required.");
        Require(request.BudgetLimit >= 0, "BudgetLimit can't be negative.");

        var apiKey = ApiKeys.New();
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            ApiKeyHash = ApiKeys.Hash(apiKey),
            BudgetUnit = request.BudgetUnit,
            BudgetPeriod = request.BudgetPeriod,
            BudgetLimit = request.BudgetLimit,
            CreatedAt = _clock.GetUtcNow()
        };
        _db.Tenants.Add(tenant);
        await _db.SaveChangesAsync(ct);
        return new CreateTenantResponse(tenant.Id, tenant.Name, apiKey);
    }

    public async Task<bool> UpdateBudgetAsync(Guid tenantId, UpdateBudgetRequest request, CancellationToken ct)
    {
        Require(request.BudgetLimit >= 0, "BudgetLimit can't be negative.");
        var tenant = await _db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return false;

        tenant.BudgetUnit = request.BudgetUnit;
        tenant.BudgetPeriod = request.BudgetPeriod;
        tenant.BudgetLimit = request.BudgetLimit;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<ProviderPlan> CreatePlanAsync(PlanRequest request, CancellationToken ct)
    {
        Validate(request);
        var plan = new ProviderPlan { Id = Guid.NewGuid(), CreatedAt = _clock.GetUtcNow() };
        Copy(request, plan);
        _db.ProviderPlans.Add(plan);
        await _db.SaveChangesAsync(ct);
        return plan;
    }

    public async Task<ProviderPlan?> UpdatePlanAsync(Guid planId, PlanRequest request, CancellationToken ct)
    {
        Validate(request);
        var plan = await _db.ProviderPlans.FirstOrDefaultAsync(p => p.Id == planId, ct);
        if (plan is null) return null;

        Copy(request, plan);
        await _db.SaveChangesAsync(ct);
        return plan;
    }

    public async Task<List<ProviderPlan>> ListPlansAsync(CancellationToken ct)
        => await _db.ProviderPlans.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);

    // Replaces the route's plan list; Priority = position in the list (1 = first).
    public async Task SetRouteAsync(string routeName, SetRouteRequest request, CancellationToken ct)
    {
        Require(!string.IsNullOrWhiteSpace(routeName), "Route name is required.");
        Require(request.PlanIds.Count > 0, "A route needs at least one plan.");
        Require(request.PlanIds.Distinct().Count() == request.PlanIds.Count, "A plan can appear only once in a route.");

        var known = await _db.ProviderPlans.Where(p => request.PlanIds.Contains(p.Id)).CountAsync(ct);
        Require(known == request.PlanIds.Count, "Unknown plan id in the list.");

        var existing = await _db.Routes.Where(r => r.RouteName == routeName).ToListAsync(ct);
        _db.Routes.RemoveRange(existing);
        for (var i = 0; i < request.PlanIds.Count; i++)
        {
            _db.Routes.Add(new RouteEntry { RouteName = routeName, ProviderPlanId = request.PlanIds[i], Priority = i + 1 });
        }
        await _db.SaveChangesAsync(ct);
    }

    private static void Validate(PlanRequest r)
    {
        Require(!string.IsNullOrWhiteSpace(r.Name), "Name is required.");
        Require(Uri.TryCreate(r.BaseUrl, UriKind.Absolute, out _), "BaseUrl must be an absolute URL, e.g. http://localhost:11434/v1.");
        Require(!string.IsNullOrWhiteSpace(r.Model), "Model is required.");
        Require(r.InputPricePer1M >= 0 && r.OutputPricePer1M >= 0 && r.MonthlyFee >= 0, "Prices can't be negative.");
        Require(r.TokensPerMinute is null or > 0, "TokensPerMinute must be positive, or null for no limit.");
        Require(Enum.IsDefined(r.ApiFormat), "ApiFormat must be OpenAi or Anthropic.");
        if (r.BillingType == BillingType.MonthlyAllowance)
            Require(r.MonthlyTokenAllowance is > 0, "A monthly allowance plan needs MonthlyTokenAllowance.");
        if (r.BillingType == BillingType.ReservedCapacity)
            Require(r.TokensPerMinute is > 0, "A reserved capacity plan needs TokensPerMinute.");
    }

    private static void Copy(PlanRequest r, ProviderPlan p)
    {
        p.Name = r.Name.Trim();
        p.BaseUrl = r.BaseUrl.Trim();
        p.Model = r.Model.Trim();
        p.BillingType = r.BillingType;
        p.InputPricePer1M = r.InputPricePer1M;
        p.OutputPricePer1M = r.OutputPricePer1M;
        p.MonthlyFee = r.MonthlyFee;
        p.MonthlyTokenAllowance = r.MonthlyTokenAllowance;
        p.OverageAllowed = r.OverageAllowed;
        p.TokensPerMinute = r.TokensPerMinute;
        p.ApiKeySetting = r.ApiKeySetting;
        p.ApiFormat = r.ApiFormat;
        p.Enabled = r.Enabled;
    }

    // The API's middleware turns this ArgumentException into a 400.
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }
}
