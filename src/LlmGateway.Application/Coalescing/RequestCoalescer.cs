using System.Collections.Concurrent;
using LlmGateway.Application.Chat;

namespace LlmGateway.Application.Coalescing;

// Identical requests in flight at once share one piece of work: the first is the leader, the rest follow.
// Singleton: one dictionary shared by every request in this process.
public sealed class RequestCoalescer
{
    // key -> the work in flight; Lazy makes sure the work STARTS only once, even if two threads race.
    private readonly ConcurrentDictionary<string, Lazy<Task<GatewayResult>>> _inFlight = new();

    // Number of keys in flight right now (for tests and debugging).
    public int InFlightCount => _inFlight.Count;

    public async Task<(GatewayResult Result, bool IsLeader)> RunAsync(string key, Func<Task<GatewayResult>> work)
    {
        var mine = new Lazy<Task<GatewayResult>>(work, LazyThreadSafetyMode.ExecutionAndPublication);

        // Atomic: exactly one caller's Lazy is stored, and everyone gets that same one back.
        var winner = _inFlight.GetOrAdd(key, mine);
        var isLeader = ReferenceEquals(winner, mine);

        try
        {
            // Leader: .Value starts the work. Followers: .Value returns the task already running.
            return (await winner.Value, isLeader);
        }
        finally
        {
            if (isLeader)
            {
                // Remove only OUR entry; the answer is already cached, so later requests get a cache hit.
                _inFlight.TryRemove(new KeyValuePair<string, Lazy<Task<GatewayResult>>>(key, mine));
            }
        }
    }
}
