using LlmGateway.Application.Abstractions;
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
    private readonly IProviderClient _provider;
    private readonly GatewayOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<ChatGateway> _logger;

    public ChatGateway(
        IGatewayDbContext db,
        IProviderClient provider,
        IOptions<GatewayOptions> options,
        TimeProvider clock,
        ILogger<ChatGateway> logger)
    {
        _db = db;
        _provider = provider;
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

        return await ProcessAsync(tenant, request, route, requestId, ct);
    }

    // Steps 5 (pick plan), 6 (provider call) and 8 (ledger).
    private async Task<GatewayResult> ProcessAsync(
        Tenant tenant, ChatRequest request, IReadOnlyList<ProviderPlan> route, Guid requestId, CancellationToken ct)
    {
        var calls = new List<LlmCall>();
        var estimatedInput = TokenEstimator.Estimate(request);
        string? lastError = null;
        var attemptNo = 0; // counts across all plans, so a second plan continues at 4, 5...

        foreach (var plan in route)
        {
            // Step 6: provider call (retry and backoff happen inside)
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
                planRows.Add(row);
            }
            calls.AddRange(planRows);

            if (result.Success)
            {
                // Ollama reports 0 input tokens when it reused its own prompt cache.
                var input = result.InputTokens > 0 ? result.InputTokens : estimatedInput;
                var output = result.OutputTokens;
                var cost = CostCalculator.PerToken(input, output, plan);

                // Only the successful (last) attempt has token counts and a cost.
                var final = planRows[^1];
                final.InputTokens = input;
                final.OutputTokens = output;
                final.MarginalCost = cost;
                await SaveCallsAsync(calls);

                return GatewayResult.Success(result.ResponseJson!, CallOutcome.Ok, plan.Name, input, output, cost);
            }

            lastError = result.Error;

            if (result.IsCallerError)
            {
                // Every plan would reject a bad request the same way, so don't fall back.
                await SaveCallsAsync(calls);
                return new GatewayResult(result.FinalStatus, result.ResponseJson ?? GatewayResult.ErrorJson(result.Error ?? "Bad request", "provider_error"), CallOutcome.Failed);
            }

            _logger.LogWarning("Plan {Plan} failed for request {RequestId}: {Error}. Trying the next plan.", plan.Name, requestId, result.Error);
        }

        await SaveCallsAsync(calls);
        return GatewayResult.Error(502, $"Every plan in this route failed. Last error: {lastError}", "all_plans_failed", CallOutcome.Failed);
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
}
