using LlmGateway.Domain.Entities;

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
}
