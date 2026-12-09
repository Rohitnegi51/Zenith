using LlmGateway.Application.Admin;
using LlmGateway.Application.Chat;
using LlmGateway.Application.Tenants;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LlmGateway.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<GatewayOptions>(configuration.GetSection(GatewayOptions.SectionName));
        services.AddSingleton(TimeProvider.System);

        // Scoped because they use the DbContext, which is scoped too.
        services.AddScoped<ChatGateway>();
        services.AddScoped<TenantAuthenticator>();
        services.AddScoped<AdminService>();

        return services;
    }
}
