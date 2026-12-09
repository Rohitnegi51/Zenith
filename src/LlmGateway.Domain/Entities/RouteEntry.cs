namespace LlmGateway.Domain.Entities;

// One plan's place in a named route; a route is all rows with the same RouteName, tried by Priority.
public sealed class RouteEntry
{
    public string RouteName { get; set; } = string.Empty;
    public Guid ProviderPlanId { get; set; }
    public int Priority { get; set; }

    public ProviderPlan Plan { get; set; } = null!;
}
