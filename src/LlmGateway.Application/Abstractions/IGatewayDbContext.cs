using LlmGateway.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace LlmGateway.Application.Abstractions;

// The database as Application sees it; Infrastructure's GatewayDbContext implements it.
public interface IGatewayDbContext
{
    DbSet<Tenant> Tenants { get; }
    DbSet<TenantBudget> TenantBudgets { get; }
    DbSet<ProviderPlan> ProviderPlans { get; }
    DbSet<RouteEntry> Routes { get; }
    DbSet<PlanUsage> PlanUsages { get; }
    DbSet<LlmCall> LlmCalls { get; }
    DbSet<CacheEntry> CacheEntries { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
