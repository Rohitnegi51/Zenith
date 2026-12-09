using System.Security.Cryptography;
using System.Text;
using LlmGateway.Application.Abstractions;
using LlmGateway.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace LlmGateway.Application.Tenants;

// Turns an API key into "which customer is calling".
public sealed class TenantAuthenticator
{
    private readonly IGatewayDbContext _db;

    public TenantAuthenticator(IGatewayDbContext db) => _db = db;

    public async Task<Tenant?> FindByApiKeyAsync(string? apiKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return null;
        }

        var hash = ApiKeys.Hash(apiKey);
        return await _db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.ApiKeyHash == hash, ct);
    }
}

public static class ApiKeys
{
    // Random key shown to the admin once, never stored.
    public static string New() => "gw_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    // What the tenant table stores.
    public static string Hash(string apiKey)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey))).ToLowerInvariant();
}
