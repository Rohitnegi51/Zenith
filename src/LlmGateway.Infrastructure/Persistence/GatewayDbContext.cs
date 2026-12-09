using LlmGateway.Application.Abstractions;
using LlmGateway.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace LlmGateway.Infrastructure.Persistence;

// EF Core's session with the PostgreSQL database.
public sealed class GatewayDbContext : DbContext, IGatewayDbContext
{
    public GatewayDbContext(DbContextOptions<GatewayDbContext> options) : base(options) { }

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<TenantBudget> TenantBudgets => Set<TenantBudget>();
    public DbSet<ProviderPlan> ProviderPlans => Set<ProviderPlan>();
    public DbSet<RouteEntry> Routes => Set<RouteEntry>();
    public DbSet<PlanUsage> PlanUsages => Set<PlanUsage>();
    public DbSet<LlmCall> LlmCalls => Set<LlmCall>();
    public DbSet<CacheEntry> CacheEntries => Set<CacheEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Picks up every IEntityTypeConfiguration in this project.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(GatewayDbContext).Assembly);
    }
}
