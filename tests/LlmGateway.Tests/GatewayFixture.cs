using System.Net.Http.Headers;
using System.Net.Http.Json;
using LlmGateway.Application.Chat;
using LlmGateway.Domain.Entities;
using LlmGateway.Domain.Enums;
using LlmGateway.Infrastructure.Persistence;
using LlmGateway.Infrastructure.Providers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace LlmGateway.Tests;

// Starts once for all tests: real PostgreSQL in Docker, the fake provider and the gateway in memory.
public sealed class GatewayFixture : IAsyncLifetime
{
    public const string AdminKey = "test-admin-key";

    // Config setting holding the key for Anthropic-format fake plans; the strict fake needs some key.
    public const string FakeAnthropicKeySetting = "Providers:FakeAnthropicKey";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder().WithImage("postgres:16").Build();

    public WebApplicationFactory<FakeProviderMarker> Fake { get; private set; } = null!;
    public WebApplicationFactory<GatewayApiMarker> Gateway { get; private set; } = null!;
    public HttpClient Admin { get; private set; } = null!;
    public HttpClient FakeControl { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        Fake = new WebApplicationFactory<FakeProviderMarker>();
        FakeControl = Fake.CreateClient();

        Gateway = new WebApplicationFactory<GatewayApiMarker>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Gateway", _postgres.GetConnectionString());
            b.UseSetting("Database:MigrateOnStartup", "true");
            b.UseSetting("Gateway:AdminKey", AdminKey);
            b.UseSetting("Gateway:RetryCount", "2");
            b.UseSetting("Gateway:RetryBaseDelayMs", "10");
            b.UseSetting("Gateway:MaxRetryAfterSeconds", "1");
            b.UseSetting("Gateway:AttemptTimeoutSeconds", "10");
            b.UseSetting("Gateway:BreakerFailureThreshold", "3");
            b.UseSetting("Gateway:BreakerOpenSeconds", "60");
            b.UseSetting(FakeAnthropicKeySetting, "fake-anthropic-key");

            // Send the gateway's provider calls to the in-memory fake provider.
            b.ConfigureTestServices(services =>
                services.AddHttpClient(ProviderClient.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => Fake.Server.CreateHandler()));
        });

        Admin = Gateway.CreateClient();
        Admin.DefaultRequestHeaders.Add("X-Admin-Key", AdminKey);
    }

    public async Task DisposeAsync()
    {
        await Gateway.DisposeAsync();
        await Fake.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    // ---------- helpers used by the tests ----------

    // Unique name so tests never share fakes, routes or plans.
    public static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    public async Task<(Guid Id, HttpClient Client)> CreateTenantAsync(
        BudgetUnit unit = BudgetUnit.Money, BudgetPeriod period = BudgetPeriod.Day, decimal limit = 1000m)
    {
        var response = await Admin.PostAsJsonAsync("/admin/tenants", new { name = Unique("tenant"), budgetUnit = unit, budgetPeriod = period, budgetLimit = limit });
        response.EnsureSuccessStatusCode();
        var created = (await response.Content.ReadFromJsonAsync<CreatedTenant>())!;

        var client = Gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.ApiKey);
        return (created.Id, client);
    }

    // A plan pointing at fake provider "fakeName"; prices are per 1M tokens.
    public async Task<Guid> CreatePlanAsync(
        string fakeName, BillingType billing = BillingType.PerToken, decimal inputPrice = 3m, decimal outputPrice = 15m,
        long? allowance = null, bool overage = false, int? tokensPerMinute = null, decimal monthlyFee = 0m,
        ApiFormat format = ApiFormat.OpenAi)
    {
        var response = await Admin.PostAsJsonAsync("/admin/plans", new
        {
            name = fakeName,
            baseUrl = $"http://localhost/p/{fakeName}/v1",
            model = "fake-model",
            billingType = billing,
            inputPricePer1M = inputPrice,
            outputPricePer1M = outputPrice,
            monthlyFee,
            monthlyTokenAllowance = allowance,
            overageAllowed = overage,
            tokensPerMinute,
            apiFormat = format,
            apiKeySetting = format == ApiFormat.Anthropic ? FakeAnthropicKeySetting : null
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<IdOnly>())!.Id;
    }

    public async Task SetRouteAsync(string route, params Guid[] planIds)
        => (await Admin.PutAsJsonAsync($"/admin/routes/{route}", new { planIds })).EnsureSuccessStatusCode();

    public async Task ControlFakeAsync(string fakeName, string? mode = null, int? delayMs = null, string[]? script = null)
        => (await FakeControl.PostAsJsonAsync($"/p/{fakeName}/control", new { mode, delayMs, script })).EnsureSuccessStatusCode();

    public async Task<int> FakeCallsAsync(string fakeName)
        => (await FakeControl.GetFromJsonAsync<FakeSnapshot>($"/p/{fakeName}/control"))!.Calls;

    public static Task<HttpResponseMessage> ChatAsync(HttpClient client, string route, string text, double? temperature = 0, int maxTokens = 50)
        => client.PostAsJsonAsync("/v1/chat/completions", new
        {
            model = route,
            messages = new[] { new { role = "user", content = text } },
            temperature,
            max_tokens = maxTokens
        });

    // Worst case the gateway reserves for ChatAsync(text, maxTokens).
    public static int WorstTokens(string text, int maxTokens)
        => TokenEstimator.Estimate(new ChatRequest { Messages = { new ChatMessage { Role = "user", Content = text } } }) + maxTokens;

    public async Task<List<LlmCall>> LedgerAsync(Guid tenantId)
    {
        using var scope = Gateway.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        return await db.LlmCalls.AsNoTracking().Where(c => c.TenantId == tenantId).OrderBy(c => c.CreatedAt).ThenBy(c => c.AttemptNo).ToListAsync();
    }

    public async Task<PlanUsage?> PlanUsageAsync(Guid planId)
    {
        using var scope = Gateway.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        return await db.PlanUsages.AsNoTracking().FirstOrDefaultAsync(u => u.ProviderPlanId == planId);
    }

    private sealed record CreatedTenant(Guid Id, string Name, string ApiKey);
    private sealed record IdOnly(Guid Id);
    private sealed record FakeSnapshot(int Calls);
}

[CollectionDefinition("gateway")]
public sealed class GatewayCollection : ICollectionFixture<GatewayFixture> { }
