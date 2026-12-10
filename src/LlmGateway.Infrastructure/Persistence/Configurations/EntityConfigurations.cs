using LlmGateway.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LlmGateway.Infrastructure.Persistence.Configurations;

// Columns become snake_case automatically; enums are stored as text so SQL stays readable.

public sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> b)
    {
        b.ToTable("tenant");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.ApiKeyHash).HasMaxLength(64).IsRequired();
        b.HasIndex(x => x.ApiKeyHash).IsUnique(); // every request looks a tenant up by this
        b.Property(x => x.BudgetUnit).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.BudgetPeriod).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.BudgetLimit).HasPrecision(18, 8);
    }
}

public sealed class TenantBudgetConfiguration : IEntityTypeConfiguration<TenantBudget>
{
    public void Configure(EntityTypeBuilder<TenantBudget> b)
    {
        b.ToTable("tenant_budget");
        b.HasKey(x => new { x.TenantId, x.PeriodStart }); // one row per customer per period
        b.Property(x => x.Spent).HasPrecision(18, 8);
        b.Property(x => x.Reserved).HasPrecision(18, 8);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId);
    }
}

public sealed class ProviderPlanConfiguration : IEntityTypeConfiguration<ProviderPlan>
{
    public void Configure(EntityTypeBuilder<ProviderPlan> b)
    {
        b.ToTable("provider_plan");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.BaseUrl).HasMaxLength(500).IsRequired();
        b.Property(x => x.Model).HasMaxLength(200).IsRequired();
        b.Property(x => x.ApiKeySetting).HasMaxLength(200);
        b.Property(x => x.BillingType).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ApiFormat).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.InputPricePer1M).HasPrecision(18, 6);
        b.Property(x => x.OutputPricePer1M).HasPrecision(18, 6);
        b.Property(x => x.MonthlyFee).HasPrecision(18, 2);
    }
}

public sealed class RouteEntryConfiguration : IEntityTypeConfiguration<RouteEntry>
{
    public void Configure(EntityTypeBuilder<RouteEntry> b)
    {
        b.ToTable("route");
        b.HasKey(x => new { x.RouteName, x.ProviderPlanId }); // a plan appears once per route
        b.Property(x => x.RouteName).HasMaxLength(100);
        b.HasOne(x => x.Plan).WithMany().HasForeignKey(x => x.ProviderPlanId);
    }
}

public sealed class PlanUsageConfiguration : IEntityTypeConfiguration<PlanUsage>
{
    public void Configure(EntityTypeBuilder<PlanUsage> b)
    {
        b.ToTable("plan_usage");
        b.HasKey(x => new { x.ProviderPlanId, x.Month }); // one row per plan per month
        b.HasOne<ProviderPlan>().WithMany().HasForeignKey(x => x.ProviderPlanId);
    }
}

public sealed class LlmCallConfiguration : IEntityTypeConfiguration<LlmCall>
{
    public void Configure(EntityTypeBuilder<LlmCall> b)
    {
        b.ToTable("llm_call");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RouteName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.MarginalCost).HasPrecision(18, 8);
        b.Property(x => x.SavedCost).HasPrecision(18, 8);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.HasIndex(x => x.CreatedAt);                     // reports filter by month
        b.HasIndex(x => new { x.TenantId, x.CreatedAt }); // GET /v1/usage
        b.HasIndex(x => x.RequestId);                     // all attempts of one request
    }
}

public sealed class CacheEntryConfiguration : IEntityTypeConfiguration<CacheEntry>
{
    public void Configure(EntityTypeBuilder<CacheEntry> b)
    {
        b.ToTable("cache_entry");
        b.HasKey(x => x.Key);
        b.Property(x => x.Key).HasMaxLength(64);
        b.Property(x => x.ResponseJson).HasColumnType("text").IsRequired();
        b.Property(x => x.OriginalCost).HasPrecision(18, 8);
        b.HasIndex(x => x.ExpiresAt); // for cleaning up expired entries
    }
}
