using LlmGateway.Application.Abstractions;
using LlmGateway.Application.Coalescing;
using LlmGateway.Application.Routing;
using LlmGateway.Domain.Entities;
using LlmGateway.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LlmGateway.Application.Chat;

// Answers one chat request: load route, try its plans in order, write the ledger.
public sealed class ChatGateway
{
    private readonly IGatewayDbContext _db;
    private readonly IBudgetStore _budgets;
    private readonly IPlanUsageStore _planUsage;
    private readonly IResponseCache _cache;
    private readonly IProviderClient _provider;
    private readonly RequestCoalescer _coalescer;
    private readonly PlanRateLimiters _limiters;
    private readonly PlanCircuitBreakers _breakers;
    private readonly GatewayOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<ChatGateway> _logger;

    public ChatGateway(
        IGatewayDbContext db,
        IBudgetStore budgets,
        IPlanUsageStore planUsage,
        IResponseCache cache,
        IProviderClient provider,
        RequestCoalescer coalescer,
        PlanRateLimiters limiters,
        PlanCircuitBreakers breakers,
        IOptions<GatewayOptions> options,
        TimeProvider clock,
        ILogger<ChatGateway> logger)
    {
        _db = db;
        _budgets = budgets;
        _planUsage = planUsage;
        _cache = cache;
        _provider = provider;
        _coalescer = coalescer;
        _limiters = limiters;
        _breakers = breakers;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    private DateTimeOffset Now => _clock.GetUtcNow();

    public async Task<GatewayResult> HandleAsync(Tenant tenant, ChatRequest request, CancellationToken ct)
    {
        var requestId = Guid.NewGuid();
        request.MaxTokens ??= _options.DefaultMaxTokens; // the worst case needs a number

        var route = await LoadRouteAsync(request.Model, ct);
        if (route.Count == 0)
        {
            return GatewayResult.Error(404, $"Unknown route '{request.Model}'.", "unknown_route", CallOutcome.Failed);
        }

        // Temperature above 0: the app wants a fresh answer every time. No cache.
        if (!CacheKeyBuilder.IsCacheable(request))
        {
            return await ProcessAsync(tenant, request, route, requestId, cacheKey: null, ct);
        }

        var cacheKey = CacheKeyBuilder.Build(tenant.Id, request);

        // Step 2: cache lookup
        var hit = await _cache.GetAsync(cacheKey, tenant.Id, Now, ct);
        if (hit is not null)
        {
            // No plan and no cost; SavedCost is the money we didn't pay again.
            var hitCall = NewCall(requestId, tenant, request.Model, CallOutcome.CacheHit, 200);
            hitCall.InputTokens = hit.InputTokens;
            hitCall.OutputTokens = hit.OutputTokens;
            hitCall.SavedCost = hit.OriginalCost;
            await SaveCallsAsync(new List<LlmCall> { hitCall });
            return GatewayResult.Success(hit.ResponseJson, CallOutcome.CacheHit, null, hit.InputTokens, hit.OutputTokens, 0m);
        }

        // Step 3: coalescing; only the leader's lambda ever runs, the followers' are thrown away.
        var (result, isLeader) = await _coalescer.RunAsync(
            cacheKey,
            () => ProcessSharedAsync(tenant, request, route, requestId, cacheKey));

        if (isLeader)
        {
            return result;
        }

        // Follower: no provider call of its own. Log what we got and what it saved, with our own DbContext.
        var outcome = result.StatusCode == 200 ? CallOutcome.Coalesced : result.Outcome;
        var followerCall = NewCall(requestId, tenant, request.Model, outcome, result.StatusCode);
        if (result.StatusCode == 200)
        {
            followerCall.InputTokens = result.InputTokens;
            followerCall.OutputTokens = result.OutputTokens;
            followerCall.SavedCost = result.MarginalCost; // the leader paid; we didn't pay again
        }
        await SaveCallsAsync(new List<LlmCall> { followerCall });

        // `with` copies the shared result; it doesn't change the one other followers hold.
        return result with { Outcome = outcome, MarginalCost = 0m };
    }

    // The leader's work when coalescing: others wait on it, so it ignores the leader's hang-up and has its own time limit.
    private async Task<GatewayResult> ProcessSharedAsync(
        Tenant tenant, ChatRequest request, IReadOnlyList<ProviderPlan> route, Guid requestId, string cacheKey)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_options.SharedCallTimeoutSeconds));
        return await ProcessAsync(tenant, request, route, requestId, cacheKey, timeout.Token);
    }

    // Steps 4 (budget) to 9 (cache store); a null cacheKey means don't save the answer.
    private async Task<GatewayResult> ProcessAsync(
        Tenant tenant, ChatRequest request, IReadOnlyList<ProviderPlan> route, Guid requestId, string? cacheKey, CancellationToken ct)
    {
        var calls = new List<LlmCall>();

        // Worst case = estimated input + the longest answer the app allows.
        var estimatedInput = TokenEstimator.Estimate(request);
        var maxOutput = request.MaxTokens!.Value;
        long worstTokens = estimatedInput + maxOutput;

        // UTC date, so every request agrees on "today" whatever the server's time zone.
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        var periodStart = BudgetPeriods.Start(tenant.BudgetPeriod, today);
        var month = BudgetPeriods.Start(BudgetPeriod.Month, today); // plan_usage is counted per month

        // Step 4: customer budget (reserve); in ₹ we don't know which plan will answer, so assume the most expensive.
        var worstBudget = tenant.BudgetUnit == BudgetUnit.Tokens
            ? worstTokens
            : route.Max(plan => CostCalculator.PerToken(estimatedInput, maxOutput, plan));

        if (!await _budgets.TryReserveAsync(tenant.Id, periodStart, worstBudget, tenant.BudgetLimit, ct))
        {
            // Nothing reserved, so nothing to settle, and no provider call.
            calls.Add(NewCall(requestId, tenant, request.Model, CallOutcome.BudgetBlocked, 402));
            await SaveCallsAsync(calls);
            return GatewayResult.Error(402, "Budget exceeded for this period.", "budget_exceeded", CallOutcome.BudgetBlocked);
        }

        var succeeded = false;
        decimal actualBudget = 0;
        try
        {
            var spilledOver = false;   // true once an earlier plan in the route was skipped for being full
            var anyPlanCalled = false; // tells "all plans full" (429) apart from "all plans failed" (502)
            string? lastError = null;
            var attemptNo = 0; // counts across all plans, so a second plan continues at 4, 5...

            foreach (var plan in route)
            {
                // Step 5: pick a plan that is healthy and has room; skipped plans get no call and no row.
                // Breaker first, so a broken plan doesn't use up tickets from its bucket.
                if (!_breakers.IsAllowed(plan.Id))
                {
                    spilledOver = true; // broken: fallback to the next plan
                    continue;
                }

                var slot = await TryTakeRoomAsync(plan, worstTokens, month, ct);
                if (slot is null)
                {
                    spilledOver = true; // full: spillover to the next plan
                    continue;
                }

                // Step 6: provider call (retry and backoff happen inside)
                anyPlanCalled = true;
                var result = await _provider.CallAsync(plan, request.ForModel(plan.Model), ct);

                // Step 8: one ledger row per attempt; every attempt may have been billed.
                var planRows = new List<LlmCall>();
                for (var i = 0; i < result.Attempts.Count; i++)
                {
                    var attempt = result.Attempts[i];
                    var isLast = i == result.Attempts.Count - 1;
                    var outcome = !isLast ? CallOutcome.Retry : result.Success ? CallOutcome.Ok : CallOutcome.Failed;
                    var row = NewCall(requestId, tenant, request.Model, outcome, attempt.HttpStatus);
                    row.ProviderPlanId = plan.Id;
                    row.AttemptNo = ++attemptNo;
                    row.LatencyMs = attempt.LatencyMs;
                    row.Error = attempt.Error;
                    row.SpilledOver = spilledOver; // answered by a lower plan because a higher one was full
                    planRows.Add(row);
                }
                calls.AddRange(planRows);

                if (result.Success)
                {
                    _breakers.RecordSuccess(plan.Id);

                    // Ollama reports 0 input tokens when it reused its own prompt cache.
                    var input = result.InputTokens > 0 ? result.InputTokens : estimatedInput;
                    var output = result.OutputTokens;
                    var cost = CostCalculator.Marginal(plan, slot.Overage, input, output); // 0 inside a prepaid plan

                    // Step 7: settle the plan's tokens now; the customer's real amount is written by the finally block below.
                    await _planUsage.SettleAsync(plan.Id, month, slot.ReservedTokens, input + output, CancellationToken.None);
                    actualBudget = tenant.BudgetUnit == BudgetUnit.Tokens ? input + output : cost;
                    succeeded = true;

                    // Only the successful (last) attempt has token counts and a cost.
                    var final = planRows[^1];
                    final.InputTokens = input;
                    final.OutputTokens = output;
                    final.MarginalCost = cost;
                    final.Overage = slot.Overage;
                    await SaveCallsAsync(calls);

                    // Step 9: save the answer as it came; None because it's already paid for, even if the app hung up.
                    if (cacheKey is not null)
                    {
                        await _cache.SetAsync(new CacheEntry
                        {
                            Key = cacheKey,
                            TenantId = tenant.Id,
                            ResponseJson = result.ResponseJson!,
                            InputTokens = input,
                            OutputTokens = output,
                            OriginalCost = cost,
                            CreatedAt = Now,
                            ExpiresAt = Now.AddMinutes(_options.CacheTtlMinutes)
                        }, CancellationToken.None);
                    }

                    return GatewayResult.Success(result.ResponseJson!, CallOutcome.Ok, plan.Name, input, output, cost);
                }

                // Failed on this plan: give its room back, before deciding what to do next.
                await _planUsage.SettleAsync(plan.Id, month, slot.ReservedTokens, 0, CancellationToken.None);
                lastError = result.Error;

                if (result.IsCallerError)
                {
                    // Every plan would reject a bad request the same way, so don't fall back.
                    await SaveCallsAsync(calls);
                    return new GatewayResult(result.FinalStatus, result.ResponseJson ?? GatewayResult.ErrorJson(result.Error ?? "Bad request", "provider_error"), CallOutcome.Failed);
                }

                // After the caller-error return, so a bad request never counts against a healthy plan.
                _breakers.RecordFailure(plan.Id);
                spilledOver = true; // fallback: the next plan's rows show it answered for a failed one
                _logger.LogWarning("Plan {Plan} failed for request {RequestId}: {Error}. Trying the next plan.", plan.Name, requestId, result.Error);
            }

            if (!anyPlanCalled)
            {
                // The providers are healthy, there's just no room this second; new tickets arrive in 1 s.
                calls.Add(NewCall(requestId, tenant, request.Model, CallOutcome.CapacityFull, 429));
                await SaveCallsAsync(calls);
                return GatewayResult.Error(429, "Every plan in this route is full or unavailable. Try again shortly.", "capacity_full", CallOutcome.CapacityFull, retryAfterSeconds: 1);
            }

            await SaveCallsAsync(calls);
            return GatewayResult.Error(502, $"Every plan in this route failed. Last error: {lastError}", "all_plans_failed", CallOutcome.Failed);
        }
        finally
        {
            // Step 7: settle the real amount, or release (0) if nothing was served; None so it runs even if the app hung up.
            await _budgets.SettleAsync(tenant.Id, periodStart, worstBudget, succeeded ? actualBudget : 0, CancellationToken.None);
        }
    }

    // Does this plan have room for worstTokens right now? Yes: the room is taken and returned as a slot. No: nothing taken, null.
    private async Task<PlanSlot?> TryTakeRoomAsync(ProviderPlan plan, long worstTokens, DateOnly month, CancellationToken ct)
    {
        if (plan.BillingType != BillingType.MonthlyAllowance)
        {
            // Pay-per-token and reserved capacity: the only limit is tokens per minute.
            if (!_limiters.TryAcquire(plan, worstTokens))
            {
                return null;
            }
            await _planUsage.ReserveAsync(plan.Id, month, worstTokens, ct); // tracked for the report
            return new PlanSlot(worstTokens, Overage: false);
        }

        // Monthly allowance: room left this month? (atomic, same idea as the customer budget)
        var overage = false;
        if (!await _planUsage.TryReserveAsync(plan.Id, month, worstTokens, plan.MonthlyTokenAllowance ?? 0, ct))
        {
            if (!plan.OverageAllowed)
            {
                return null;
            }
            await _planUsage.ReserveAsync(plan.Id, month, worstTokens, ct);
            overage = true; // past the allowance: this call is charged the overage price
        }

        // Allowance first because it can be given back; bucket tickets can't (lesson 06).
        if (!_limiters.TryAcquire(plan, worstTokens))
        {
            await _planUsage.SettleAsync(plan.Id, month, worstTokens, 0, CancellationToken.None); // give it back
            return null;
        }

        return new PlanSlot(worstTokens, overage);
    }

    private async Task<IReadOnlyList<ProviderPlan>> LoadRouteAsync(string routeName, CancellationToken ct)
        => await _db.Routes
            .AsNoTracking()
            .Where(r => r.RouteName == routeName && r.Plan.Enabled)
            .OrderBy(r => r.Priority)
            .Select(r => r.Plan)
            .ToListAsync(ct);

    private async Task SaveCallsAsync(List<LlmCall> calls)
    {
        _db.LlmCalls.AddRange(calls);
        await _db.SaveChangesAsync(CancellationToken.None); // the ledger must be written even if the app hung up
    }

    private LlmCall NewCall(Guid requestId, Tenant tenant, string routeName, CallOutcome outcome, int httpStatus) => new()
    {
        Id = Guid.NewGuid(),
        RequestId = requestId,
        TenantId = tenant.Id,
        RouteName = routeName,
        AttemptNo = 0,
        Outcome = outcome,
        HttpStatus = httpStatus == 0 ? null : httpStatus, // 0 = no response at all
        CreatedAt = Now
    };

    // Room taken on one plan: how many tokens were reserved, and whether it is overage.
    private sealed record PlanSlot(long ReservedTokens, bool Overage);
}
