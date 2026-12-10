using LlmGateway.Domain.Enums;

namespace LlmGateway.Domain.Entities;

// One way to reach one model, and how the company pays for it.
public sealed class ProviderPlan
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;

    // Base URL, e.g. http://localhost:11434/v1; ApiFormat decides what the gateway adds to it.
    public string BaseUrl { get; set; } = string.Empty;

    // Model name the provider expects, e.g. qwen2.5:1.5b.
    public string Model { get; set; } = string.Empty;

    // Name of the config setting holding the provider key; null when no key is needed.
    public string? ApiKeySetting { get; set; }

    // Format the provider speaks; the gateway translates to and from it.
    public ApiFormat ApiFormat { get; set; } = ApiFormat.OpenAi;

    public BillingType BillingType { get; set; } = BillingType.PerToken;

    // Prices per 1M tokens; on a monthly allowance these are the overage prices.
    public decimal InputPricePer1M { get; set; }
    public decimal OutputPricePer1M { get; set; }

    // Fixed monthly fee; 0 for pay-per-token.
    public decimal MonthlyFee { get; set; }

    // Tokens included per month (MonthlyAllowance only).
    public long? MonthlyTokenAllowance { get; set; }

    // MonthlyAllowance only: keep going past the allowance at the overage price.
    public bool OverageAllowed { get; set; }

    // Reserved speed for ReservedCapacity, the provider rate limit otherwise; null = no limit.
    public int? TokensPerMinute { get; set; }

    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}
