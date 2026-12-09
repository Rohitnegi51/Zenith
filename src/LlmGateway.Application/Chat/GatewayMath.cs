using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LlmGateway.Domain.Entities;
using LlmGateway.Domain.Enums;

namespace LlmGateway.Application.Chat;

public static class TokenEstimator
{
    // Chars / 3 (not / 4) on purpose: guess high so the worst case is never too small.
    public static int Estimate(ChatRequest request)
    {
        var total = 3;
        foreach (var message in request.Messages)
        {
            total += 4 + (message.Content.Length + 2) / 3;
        }
        return total;
    }
}

public static class CostCalculator
{
    // Marginal cost of a pay-per-token call; prices are per 1M tokens.
    public static decimal PerToken(int inputTokens, int outputTokens, ProviderPlan plan)
        => (inputTokens * plan.InputPricePer1M + outputTokens * plan.OutputPricePer1M) / 1_000_000m;

    // The extra money this one call caused: 0 inside a prepaid plan, because the monthly fee is paid anyway.
    // On a monthly allowance the plan's prices are the overage prices; an unknown billing type throws instead of costing 0.
    public static decimal Marginal(ProviderPlan plan, bool overage, int inputTokens, int outputTokens)
        => plan.BillingType switch
        {
            BillingType.PerToken => PerToken(inputTokens, outputTokens, plan),
            BillingType.MonthlyAllowance => overage ? PerToken(inputTokens, outputTokens, plan) : 0m,
            BillingType.ReservedCapacity => 0m,
            _ => throw new ArgumentOutOfRangeException(nameof(plan))
        };
}

public static class CacheKeyBuilder
{
    // Only temperature 0 is cached; above 0 the app wants a different answer each time.
    public static bool IsCacheable(ChatRequest request) => request.Temperature == 0;

    // SHA-256 of everything that changes the answer, including the tenant (so B never gets A's answer).
    public static string Build(Guid tenantId, ChatRequest request)
    {
        // Fixed property order, so the same request always gives the same JSON text.
        var canonical = JsonSerializer.Serialize(new
        {
            tenant = tenantId,
            route = request.Model,
            messages = request.Messages.Select(m => new { role = m.Role, content = m.Content }),
            temperature = request.Temperature,
            max_tokens = request.MaxTokens
        });
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

public static class BudgetPeriods
{
    // First day of the period containing today; every request in the period lands on the same budget row.
    public static DateOnly Start(BudgetPeriod period, DateOnly today) => period switch
    {
        BudgetPeriod.Day => today,
        BudgetPeriod.Month => new DateOnly(today.Year, today.Month, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(period))
    };
}
