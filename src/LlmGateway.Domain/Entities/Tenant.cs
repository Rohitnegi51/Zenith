using LlmGateway.Domain.Enums;

namespace LlmGateway.Domain.Entities;

// One customer of the gateway, e.g. "ACME Logistics".
public sealed class Tenant
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;

    // SHA-256 of the API key; the key itself is never stored.
    public string ApiKeyHash { get; set; } = string.Empty;

    public BudgetUnit BudgetUnit { get; set; } = BudgetUnit.Money;
    public BudgetPeriod BudgetPeriod { get; set; } = BudgetPeriod.Day;

    // Allowed use per period, in BudgetUnit.
    public decimal BudgetLimit { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
