using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace LlmGateway.Application.Routing;

// One circuit breaker per plan. Closed = normal, count failures in a row. Open = after N in a row, skip the
// plan for BreakerOpenSeconds. Half-open = then let requests try: one success closes, one failure re-opens.
// Singleton: every request must see the same breaker state.
public sealed class PlanCircuitBreakers
{
    private readonly ConcurrentDictionary<Guid, Breaker> _breakers = new();
    private readonly GatewayOptions _options;
    private readonly TimeProvider _clock;

    public PlanCircuitBreakers(IOptions<GatewayOptions> options, TimeProvider clock)
    {
        _options = options.Value;
        _clock = clock;
    }

    // False while the plan's breaker is open: skip this plan.
    public bool IsAllowed(Guid planId) => Get(planId).IsAllowed(_clock.GetUtcNow());

    public void RecordSuccess(Guid planId) => Get(planId).RecordSuccess();

    public void RecordFailure(Guid planId)
        => Get(planId).RecordFailure(
            _clock.GetUtcNow(),
            _options.BreakerFailureThreshold,
            TimeSpan.FromSeconds(_options.BreakerOpenSeconds));

    // "Closed", "Open" or "HalfOpen" (for the report in lesson 09).
    public string StateOf(Guid planId) => Get(planId).State(_clock.GetUtcNow());

    // First time a plan id is seen: a new breaker, closed.
    private Breaker Get(Guid planId) => _breakers.GetOrAdd(planId, _ => new Breaker());

    private sealed class Breaker
    {
        // Many requests change one breaker at once, so every method runs inside this lock.
        private readonly object _lock = new();
        private int _failuresInARow;
        private DateTimeOffset? _openUntil;
        private bool _halfOpen;

        public bool IsAllowed(DateTimeOffset now)
        {
            lock (_lock)
            {
                if (_openUntil is null)
                {
                    return true;               // closed (or already half-open)
                }

                if (now < _openUntil)
                {
                    return false;              // open: skip
                }

                _openUntil = null;             // time is up: half-open, let requests try (no timer needed)
                _halfOpen = true;
                return true;
            }
        }

        public void RecordSuccess()
        {
            lock (_lock)
            {
                _failuresInARow = 0;           // any success resets the count: failures "in a row"
                _openUntil = null;
                _halfOpen = false;             // closed again
            }
        }

        public void RecordFailure(DateTimeOffset now, int threshold, TimeSpan openFor)
        {
            lock (_lock)
            {
                _failuresInARow++;
                if (_halfOpen || _failuresInARow >= threshold)
                {
                    _openUntil = now + openFor; // open (at once if the half-open try failed)
                    _halfOpen = false;
                    _failuresInARow = 0;
                }
            }
        }

        public string State(DateTimeOffset now)
        {
            lock (_lock)
            {
                if (_openUntil is not null && now < _openUntil) return "Open";
                if (_halfOpen || _openUntil is not null) return "HalfOpen";
                return "Closed";
            }
        }
    }
}
