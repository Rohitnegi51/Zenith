using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LlmGateway.Domain.Enums;
using static LlmGateway.Tests.GatewayFixture;

namespace LlmGateway.Tests;

[Collection("gateway")]
public sealed class GatewayTests(GatewayFixture f)
{
    [Fact]
    public async Task Lesson01_PassThrough_WritesOneLedgerRowWithCost()
    {
        var fake = Unique("main");
        var plan = await f.CreatePlanAsync(fake, inputPrice: 3m, outputPrice: 15m);
        var route = Unique("route");
        await f.SetRouteAsync(route, plan);
        var (tenantId, app) = await f.CreateTenantAsync();

        var response = await ChatAsync(app, route, "Extract pickup and delivery from: Dallas to Chicago, 10,000 lbs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(fake, response.Headers.GetValues("X-Gateway-Plan").Single());
        var row = Assert.Single(await f.LedgerAsync(tenantId));
        Assert.Equal(CallOutcome.Ok, row.Outcome);
        Assert.True(row.InputTokens > 0);
        Assert.Equal(20, row.OutputTokens); // the fake always answers with 20 output tokens here
        Assert.Equal((row.InputTokens * 3m + row.OutputTokens * 15m) / 1_000_000m, row.MarginalCost);
    }

    [Fact]
    public async Task Lesson02_RateLimited429_IsRetriedThenSucceeds()
    {
        var fake = Unique("main");
        await f.ControlFakeAsync(fake, script: ["429", "429", "ok"]); // 429 with retry-after: 0, twice
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(fake));
        var (tenantId, app) = await f.CreateTenantAsync();

        var response = await ChatAsync(app, route, "hello");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, await f.FakeCallsAsync(fake));
        var outcomes = (await f.LedgerAsync(tenantId)).Select(c => c.Outcome).ToArray();
        Assert.Equal([CallOutcome.Retry, CallOutcome.Retry, CallOutcome.Ok], outcomes);
    }

    [Fact]
    public async Task Lesson02_SpendCap429_IsNotRetried()
    {
        var fake = Unique("main");
        await f.ControlFakeAsync(fake, mode: "429-spend-cap"); // 429 with no retry-after
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(fake));
        var (_, app) = await f.CreateTenantAsync();

        var response = await ChatAsync(app, route, "hello");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(1, await f.FakeCallsAsync(fake)); // one attempt, no retries
    }

    [Fact]
    public async Task Lesson03_SameRequestTwice_SecondIsCacheHit_AndCacheIsPerTenant()
    {
        var fake = Unique("main");
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(fake));
        var (_, appA) = await f.CreateTenantAsync();
        var (_, appB) = await f.CreateTenantAsync();

        var first = await ChatAsync(appA, route, "same question");
        var second = await ChatAsync(appA, route, "same question");
        var otherTenant = await ChatAsync(appB, route, "same question");

        Assert.Equal("Ok", first.Headers.GetValues("X-Gateway-Outcome").Single());
        Assert.Equal("CacheHit", second.Headers.GetValues("X-Gateway-Outcome").Single());
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal("Ok", otherTenant.Headers.GetValues("X-Gateway-Outcome").Single()); // B never gets A's answer
        Assert.Equal(2, await f.FakeCallsAsync(fake));
    }

    [Fact]
    public async Task Lesson04_HundredIdenticalParallelRequests_OneProviderCall()
    {
        var fake = Unique("main");
        await f.ControlFakeAsync(fake, delayMs: 500); // the LLM "thinks" for half a second
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(fake));
        var (_, app) = await f.CreateTenantAsync();

        // Start 100 requests without waiting for each, then wait for all of them.
        var responses = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => ChatAsync(app, route, "identical question")));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, await f.FakeCallsAsync(fake));
        var outcomes = responses.Select(r => r.Headers.GetValues("X-Gateway-Outcome").Single()).ToList();
        Assert.Equal(1, outcomes.Count(o => o == "Ok"));
        Assert.Equal(99, outcomes.Count(o => o is "Coalesced" or "CacheHit")); // late arrivals hit the cache instead
    }

    [Fact]
    public async Task Lesson05_BudgetRace_ExactlyTenOfFiftySucceed()
    {
        var fake = Unique("main");
        await f.ControlFakeAsync(fake, delayMs: 1000); // all 50 reserve before any settles
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(fake));

        // Every request has the same size, so the same worst case.
        static string Text(int i) => $"Load {i:D3}: Dallas to Chicago";
        var worst = WorstTokens(Text(0), 50);
        var (tenantId, app) = await f.CreateTenantAsync(BudgetUnit.Tokens, BudgetPeriod.Day, limit: worst * 10);

        // temperature 1: no cache, no coalescing. 50 different requests at the same moment.
        var responses = await Task.WhenAll(Enumerable.Range(0, 50).Select(i => ChatAsync(app, route, Text(i), temperature: 1)));

        Assert.Equal(10, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(40, responses.Count(r => r.StatusCode == HttpStatusCode.PaymentRequired));
        Assert.Equal(10, await f.FakeCallsAsync(fake));
    }

    [Fact]
    public async Task Lesson06_RateLimiter_CapsABurst()
    {
        var fake = Unique("main");
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(fake, tokensPerMinute: 500));
        var (_, app) = await f.CreateTenantAsync();

        // Each request takes 60 tickets, so a full bucket of 500 fits 8.
        static string Text(int i) => $"Burst {i:D3}";
        var allowed = 500 / WorstTokens(Text(0), 50);

        // temperature 1: no cache, no coalescing. 20 different requests at once.
        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => ChatAsync(app, route, Text(i), temperature: 1)));

        var ok = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        Assert.InRange(ok, allowed, allowed + 1); // +1: the bucket may refill a little during the test
        Assert.Equal(20 - ok, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(ok, await f.FakeCallsAsync(fake));
    }

    [Fact]
    public async Task Lesson07_BrokenPlan_FallsBack_ThenBreakerSkipsIt()
    {
        var main = Unique("main");
        var backup = Unique("backup");
        await f.ControlFakeAsync(main, mode: "500");
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(main), await f.CreatePlanAsync(backup));
        var (_, app) = await f.CreateTenantAsync();

        // One after another, different text and temperature 1: no cache, no coalescing.
        for (var i = 0; i < 5; i++)
        {
            var response = await ChatAsync(app, route, $"request {i}", temperature: 1);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(backup, response.Headers.GetValues("X-Gateway-Plan").Single());
        }

        // 3 requests x 3 attempts (1 + 2 retries) hit main, then the breaker opened and main was skipped.
        Assert.Equal(9, await f.FakeCallsAsync(main));
        Assert.Equal(5, await f.FakeCallsAsync(backup));
    }

    [Fact]
    public async Task Lesson08_ReservedCapacity_SpillsOverToPayPerToken()
    {
        var reserved = Unique("reserved");
        var payg = Unique("payg");
        var reservedPlan = await f.CreatePlanAsync(reserved, BillingType.ReservedCapacity, 0, 0, tokensPerMinute: 1000, monthlyFee: 500);
        var paygPlan = await f.CreatePlanAsync(payg);
        var route = Unique("route");
        await f.SetRouteAsync(route, reservedPlan, paygPlan);
        var (tenantId, app) = await f.CreateTenantAsync();

        // 62 tickets per request, so about 16 fit in the reserved plan's 1,000; the rest spill over.
        static string Text(int i) => $"Spill {i:D3} test";
        var fits = 1000 / WorstTokens(Text(0), 50);

        var responses = await Task.WhenAll(Enumerable.Range(0, 30).Select(i => ChatAsync(app, route, Text(i), temperature: 1)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var onReserved = await f.FakeCallsAsync(reserved);
        Assert.InRange(onReserved, fits, fits + 1); // +1: the bucket may refill a little during the test
        Assert.Equal(30 - onReserved, await f.FakeCallsAsync(payg));

        var ledger = await f.LedgerAsync(tenantId);
        Assert.All(ledger.Where(c => c.ProviderPlanId == paygPlan), c => Assert.True(c.SpilledOver));
        Assert.All(ledger.Where(c => c.ProviderPlanId == reservedPlan), c => Assert.Equal(0m, c.MarginalCost));
    }

    [Fact]
    public async Task Lesson08_MonthlyAllowance_StopsAtItsLimit()
    {
        var monthly = Unique("monthly");
        var payg = Unique("payg");
        var monthlyPlan = await f.CreatePlanAsync(monthly, BillingType.MonthlyAllowance, 3, 15, allowance: 500, monthlyFee: 100);
        var route = Unique("route");
        await f.SetRouteAsync(route, monthlyPlan, await f.CreatePlanAsync(payg));
        var (_, app) = await f.CreateTenantAsync();

        // Each call really uses about 30 tokens, so 30 calls (~900 tokens) must go past the 500 allowance.
        for (var i = 0; i < 30; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await ChatAsync(app, route, $"Allowance {i:D3}", temperature: 1)).StatusCode);
        }

        var usage = await f.PlanUsageAsync(monthlyPlan);
        Assert.NotNull(usage);
        Assert.True(usage.TokensUsed <= 500, $"used {usage.TokensUsed} of 500"); // never past the allowance
        Assert.Equal(0, usage.TokensReserved);                                  // every reservation was settled
        Assert.True(await f.FakeCallsAsync(monthly) > 0);
        Assert.True(await f.FakeCallsAsync(payg) > 0);
    }

    [Fact]
    public async Task Lesson08_MonthlyAllowance_WithOverage_KeepsGoingAndCharges()
    {
        var monthly = Unique("monthly");
        var plan = await f.CreatePlanAsync(monthly, BillingType.MonthlyAllowance, 3, 15, allowance: 100, overage: true, monthlyFee: 100);
        var route = Unique("route");
        await f.SetRouteAsync(route, plan);
        var (tenantId, app) = await f.CreateTenantAsync();

        // Allowance 100: the first two calls fit (cost 0), the rest are overage (charged the plan's prices).
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await ChatAsync(app, route, $"Overage {i:D3}", temperature: 1)).StatusCode);
        }

        var ok = (await f.LedgerAsync(tenantId)).Where(c => c.Outcome == CallOutcome.Ok).ToList();
        Assert.Equal(5, ok.Count);
        Assert.Contains(ok, c => !c.Overage && c.MarginalCost == 0m);
        Assert.Contains(ok, c => c.Overage && c.MarginalCost > 0m);
    }

    [Fact]
    public async Task Lesson09_Report_ShowsSavingsAndNoOverspends()
    {
        var fake = Unique("main");
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(fake));
        var (tenantId, app) = await f.CreateTenantAsync();
        await ChatAsync(app, route, "report question");
        await ChatAsync(app, route, "report question"); // cache hit

        var report = await f.Admin.GetFromJsonAsync<ReportDto>("/admin/report");

        Assert.NotNull(report);
        Assert.Equal(0, report.BudgetOverspends); // across every tenant the earlier tests created too
        var mine = Assert.Single(report.Tenants, t => t.TenantId == tenantId);
        Assert.Equal(1, mine.ProviderAnswers);
        Assert.Equal(1, mine.CacheHits);
        Assert.True(mine.SavedCost > 0);
    }

    // Only the JSON fields the test reads; ReadFromJsonAsync ignores the rest.
    private sealed record ReportDto(int BudgetOverspends, List<TenantRowDto> Tenants);
    private sealed record TenantRowDto(Guid TenantId, int ProviderAnswers, int CacheHits, decimal SavedCost);

    [Fact]
    public async Task StreamRequest_IsRefusedBeforeAnyProviderCall()
    {
        var fake = Unique("main");
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(fake));
        var (tenantId, app) = await f.CreateTenantAsync();

        // Apps that ask for word-by-word streaming must get a clear error, not a paid call with an empty answer.
        var response = await app.PostAsJsonAsync("/v1/chat/completions", new
        {
            model = route,
            messages = new[] { new { role = "user", content = "stream me" } },
            stream = true
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("streaming_not_supported", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await f.FakeCallsAsync(fake)); // nothing was paid for
        Assert.Empty(await f.LedgerAsync(tenantId));
    }

    [Fact]
    public async Task AnthropicPlan_AnswersInOpenAiFormat_AndCountsCachedTokens()
    {
        // The same request through an OpenAI-format plan and an Anthropic-format plan.
        var openAiRoute = Unique("route");
        await f.SetRouteAsync(openAiRoute, await f.CreatePlanAsync(Unique("openai")));
        var anthropicRoute = Unique("route");
        await f.SetRouteAsync(anthropicRoute, await f.CreatePlanAsync(Unique("claude"), format: ApiFormat.Anthropic));
        var (openAiTenant, openAiApp) = await f.CreateTenantAsync();
        var (anthropicTenant, anthropicApp) = await f.CreateTenantAsync();

        await PostWithSystemMessageAsync(openAiApp, openAiRoute);
        var response = await PostWithSystemMessageAsync(anthropicApp, anthropicRoute);

        // 200 = the strict fake got x-api-key, anthropic-version and max_tokens, and no temperature.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        var choice = answer.GetProperty("choices")[0];
        Assert.Equal("Fake answer #1 to: Dallas to Chicago, 10,000 lbs", choice.GetProperty("message").GetProperty("content").GetString());
        Assert.Equal("stop", choice.GetProperty("finish_reason").GetString());

        // Same tokens and cost as the OpenAI plan: the system text was sent, and the cached half was added back.
        var openAiRow = Assert.Single(await f.LedgerAsync(openAiTenant));
        var anthropicRow = Assert.Single(await f.LedgerAsync(anthropicTenant));
        Assert.Equal(openAiRow.InputTokens, anthropicRow.InputTokens);
        Assert.Equal(anthropicRow.InputTokens, answer.GetProperty("usage").GetProperty("prompt_tokens").GetInt32());
        Assert.Equal(20, anthropicRow.OutputTokens);
        Assert.Equal(openAiRow.MarginalCost, anthropicRow.MarginalCost);
    }

    [Fact]
    public async Task AnthropicPlanDown_FallsBackToOpenAiPlan()
    {
        var claude = Unique("claude");
        await f.ControlFakeAsync(claude, mode: "529"); // Anthropic's "overloaded", on every attempt
        var backup = Unique("openai");
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(claude, format: ApiFormat.Anthropic), await f.CreatePlanAsync(backup));
        var (_, app) = await f.CreateTenantAsync();

        var response = await ChatAsync(app, route, "Dallas to Chicago, 10,000 lbs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(backup, response.Headers.GetValues("X-Gateway-Plan").Single());
        Assert.Equal(3, await f.FakeCallsAsync(claude)); // first try + 2 retries, then the next plan
    }

    [Fact]
    public async Task AnthropicPlan_UnreadableAnswer_FallsBackAndIsNotCharged()
    {
        var claude = Unique("claude");
        await f.ControlFakeAsync(claude, mode: "unreadable"); // 200, but not an answer
        var backup = Unique("openai");
        var route = Unique("route");
        await f.SetRouteAsync(route, await f.CreatePlanAsync(claude, format: ApiFormat.Anthropic), await f.CreatePlanAsync(backup));
        var (tenantId, app) = await f.CreateTenantAsync();

        var response = await ChatAsync(app, route, "Dallas to Chicago, 10,000 lbs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(backup, response.Headers.GetValues("X-Gateway-Plan").Single());
        var rows = await f.LedgerAsync(tenantId);
        Assert.Single(rows, r => r.Outcome == CallOutcome.Ok); // only the backup's answer is paid for
        Assert.Contains(rows, r => r.Outcome == CallOutcome.Failed && r.MarginalCost == 0m);
    }

    // A system message plus a user message, like a real extraction app sends.
    private static Task<HttpResponseMessage> PostWithSystemMessageAsync(HttpClient app, string route)
        => app.PostAsJsonAsync("/v1/chat/completions", new
        {
            model = route,
            messages = new[]
            {
                new { role = "system", content = "Extract pickup city, delivery city and weight. Answer with JSON only." },
                new { role = "user", content = "Dallas to Chicago, 10,000 lbs" }
            },
            temperature = 0,
            max_tokens = 50
        });

}
