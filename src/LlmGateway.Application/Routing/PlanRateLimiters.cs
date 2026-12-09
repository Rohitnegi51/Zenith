using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using LlmGateway.Domain.Entities;

namespace LlmGateway.Application.Routing;

// One token bucket per plan: holds TokensPerMinute tickets and refills 1/60 of them every second.
// A request takes its worst-case token count before the call. Singleton: every request shares the buckets.
public sealed class PlanRateLimiters : IDisposable
{
    private readonly ConcurrentDictionary<Guid, Bucket> _buckets = new();

    // Take `tokens` tickets without waiting; false if there aren't enough. Plans with no limit always have room.
    public bool TryAcquire(ProviderPlan plan, long tokens)
    {
        if (plan.TokensPerMinute is not int tokensPerMinute)
        {
            return true;
        }

        if (tokens > tokensPerMinute)
        {
            return false; // bigger than the whole bucket: this plan can never take it (and AttemptAcquire would throw)
        }

        // Re-create the bucket if an admin changed the plan's TokensPerMinute.
        var bucket = _buckets.AddOrUpdate(
            plan.Id,
            _ => new Bucket(tokensPerMinute),
            (_, existing) => existing.TokensPerMinute == tokensPerMinute ? existing : new Bucket(tokensPerMinute));

        // Tickets are never given back, even if the real answer is smaller: we send less than allowed, never more.
        using var lease = bucket.Limiter.AttemptAcquire((int)tokens);
        return lease.IsAcquired;
    }

    // Each limiter owns a timer; the DI container calls this when the app shuts down.
    public void Dispose()
    {
        foreach (var bucket in _buckets.Values)
        {
            bucket.Limiter.Dispose();
        }
    }

    private sealed class Bucket
    {
        public Bucket(int tokensPerMinute)
        {
            TokensPerMinute = tokensPerMinute;
            Limiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
            {
                TokenLimit = tokensPerMinute,                          // bucket size: one minute's worth
                TokensPerPeriod = Math.Max(1, tokensPerMinute / 60),   // refill a 60th...
                ReplenishmentPeriod = TimeSpan.FromSeconds(1),         // ...every second
                QueueLimit = 0,                                        // never wait: no room = try the next plan
                AutoReplenishment = true
            });
        }

        public int TokensPerMinute { get; }
        public TokenBucketRateLimiter Limiter { get; }
    }
}
