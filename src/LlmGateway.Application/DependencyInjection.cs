using LlmGateway.Application.Admin;
using LlmGateway.Application.Chat;
using LlmGateway.Application.Coalescing;
using LlmGateway.Application.Reports;
using LlmGateway.Application.Routing;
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

        // Singletons: in-memory state shared by every request; scoped would give each request an empty one.
        services.AddSingleton<RequestCoalescer>();
        services.AddSingleton<PlanRateLimiters>();
        services.AddSingleton<PlanCircuitBreakers>();

        // Scoped because they use the DbContext, which is scoped too.
        services.AddScoped<ChatGateway>();
        services.AddScoped<TenantAuthenticator>();
        services.AddScoped<AdminService>();
        services.AddScoped<ReportService>();

        return services;
    }
}
