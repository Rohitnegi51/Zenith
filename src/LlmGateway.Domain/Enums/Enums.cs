namespace LlmGateway.Domain.Enums;

// What a customer's budget is counted in.
public enum BudgetUnit
{
    Money = 0,  // each call uses up its marginal cost
    Tokens = 1  // each call uses up its input + output tokens
}

// How often a customer's budget starts again from zero.
public enum BudgetPeriod
{
    Day = 0,
    Month = 1
}

// How the company pays for one provider plan.
public enum BillingType
{
    PerToken = 0,          // price x tokens used
    MonthlyAllowance = 1,  // fixed fee for N tokens a month; past N blocked or charged overage
    ReservedCapacity = 2   // fixed fee for a guaranteed tokens-per-minute, used or not
}

// What happened to one attempt. One llm_call row has exactly one outcome.
public enum CallOutcome
{
    Ok = 0,            // a provider answered
    CacheHit = 1,      // answered from the cache, no provider call
    Coalesced = 2,     // shared an identical in-flight request's answer
    Retry = 3,         // attempt failed and the gateway tried again
    Failed = 4,        // attempt failed and the gateway gave up on that plan
    BudgetBlocked = 5, // customer had no budget left
    CapacityFull = 6   // every plan in the route was full
}

// Which request and answer format a plan's provider speaks. Apps always talk OpenAI format to the gateway.
public enum ApiFormat
{
    OpenAi = 0,   // POST {BaseUrl}/chat/completions, key in "Authorization: Bearer"
    Anthropic = 1 // POST {BaseUrl}/messages, key in "x-api-key"
}
