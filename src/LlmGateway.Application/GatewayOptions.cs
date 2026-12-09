namespace LlmGateway.Application;

// Settings from the "Gateway" section of appsettings.json.
public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    // Secret for the /admin endpoints, sent in the X-Admin-Key header.
    public string AdminKey { get; set; } = string.Empty;

    // max_tokens used when the app sends none; the worst case needs a number.
    public int DefaultMaxTokens { get; set; } = 256;

    public int MaxAllowedMaxTokens { get; set; } = 4096;

    public int CacheTtlMinutes { get; set; } = 60;

    // Extra attempts after the first one fails with a temporary error.
    public int RetryCount { get; set; } = 2;

    // First backoff delay; doubles each retry.
    public int RetryBaseDelayMs { get; set; } = 500;

    // Cap on waiting, even if the provider's retry-after asks for more.
    public int MaxRetryAfterSeconds { get; set; } = 30;

    public int AttemptTimeoutSeconds { get; set; } = 60;

    // Failures in a row that open a plan's circuit breaker.
    public int BreakerFailureThreshold { get; set; } = 5;

    public int BreakerOpenSeconds { get; set; } = 30;

    // Time limit for a coalesced (shared) call.
    public int SharedCallTimeoutSeconds { get; set; } = 180;
}
