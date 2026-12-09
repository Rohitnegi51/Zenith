using LlmGateway.Application.Abstractions;
using LlmGateway.Infrastructure.Persistence;
using LlmGateway.Infrastructure.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LlmGateway.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        // Connection string is read when the DbContext is created, so tests can swap it.
        services.AddDbContext<GatewayDbContext>((sp, options) =>
            options
                .UseNpgsql(sp.GetRequiredService<IConfiguration>().GetConnectionString("Gateway"))
                .UseSnakeCaseNamingConvention());

        services.AddScoped<IGatewayDbContext>(sp => sp.GetRequiredService<GatewayDbContext>());
        services.AddScoped<IResponseCache, ResponseCache>(); // scoped: it uses the scoped DbContext
        services.AddScoped<IBudgetStore, BudgetStore>();
        services.AddScoped<IPlanUsageStore, PlanUsageStore>();

        // One named HttpClient for every provider; Polly sets the per-attempt timeout, so this one is off.
        services.AddHttpClient(OpenAiCompatibleProviderClient.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton<IProviderClient, OpenAiCompatibleProviderClient>();

        return services;
    }
}
