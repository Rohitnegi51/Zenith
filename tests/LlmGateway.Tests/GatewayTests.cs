using System.Net;
using System.Net.Http.Json;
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
}
