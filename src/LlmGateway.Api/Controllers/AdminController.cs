using System.Security.Cryptography;
using System.Text;
using LlmGateway.Application;
using LlmGateway.Application.Admin;
using LlmGateway.Application.Reports;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace LlmGateway.Api.Controllers;

// Returns 401 unless the X-Admin-Key header matches Gateway:AdminKey.
public sealed class AdminKeyAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var expected = context.HttpContext.RequestServices.GetRequiredService<IOptions<GatewayOptions>>().Value.AdminKey;
        var given = context.HttpContext.Request.Headers["X-Admin-Key"].ToString();

        // FixedTimeEquals: the compare time doesn't leak how many characters matched.
        var ok = !string.IsNullOrEmpty(expected)
                 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));
        if (!ok)
        {
            context.Result = new UnauthorizedResult();
        }
    }
}

// Admin endpoints for customers, plans and routes; every call needs X-Admin-Key.
[ApiController]
[Route("admin")]
[AdminKey]
public sealed class AdminController : ControllerBase
{
    private readonly AdminService _admin;
    private readonly ReportService _reports;

    public AdminController(AdminService admin, ReportService reports)
    {
        _admin = admin;
        _reports = reports;
    }

    [HttpPost("tenants")]
    public async Task<IActionResult> CreateTenant(CreateTenantRequest request, CancellationToken ct)
        => Ok(await _admin.CreateTenantAsync(request, ct));

    [HttpPut("tenants/{id:guid}/budget")]
    public async Task<IActionResult> UpdateBudget(Guid id, UpdateBudgetRequest request, CancellationToken ct)
        => await _admin.UpdateBudgetAsync(id, request, ct) ? NoContent() : NotFound();

    [HttpGet("plans")]
    public async Task<IActionResult> ListPlans(CancellationToken ct) => Ok(await _admin.ListPlansAsync(ct));

    [HttpPost("plans")]
    public async Task<IActionResult> CreatePlan(PlanRequest request, CancellationToken ct)
        => Ok(await _admin.CreatePlanAsync(request, ct));

    [HttpPut("plans/{id:guid}")]
    public async Task<IActionResult> UpdatePlan(Guid id, PlanRequest request, CancellationToken ct)
        => await _admin.UpdatePlanAsync(id, request, ct) is { } plan ? Ok(plan) : NotFound();

    [HttpPut("routes/{name}")]
    public async Task<IActionResult> SetRoute(string name, SetRouteRequest request, CancellationToken ct)
    {
        await _admin.SetRouteAsync(name, request, ct);
        return NoContent();
    }

    // The month's numbers. month = any day in that month, e.g. 2026-12-01. Default: this month.
    [HttpGet("report")]
    public async Task<IActionResult> Report([FromQuery] DateOnly? month, CancellationToken ct)
        => Ok(await _reports.GetReportAsync(month ?? DateOnly.FromDateTime(DateTime.UtcNow), ct));
}
