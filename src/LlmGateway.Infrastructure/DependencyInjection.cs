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

        // One named HttpClient for every provider; a local model can be slow, so 60 s per call.
        services.AddHttpClient(OpenAiCompatibleProviderClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60));
        services.AddSingleton<IProviderClient, OpenAiCompatibleProviderClient>();

        return services;
    }
}
