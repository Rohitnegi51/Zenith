using LlmGateway.Application.Abstractions;
using LlmGateway.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace LlmGateway.Infrastructure.Persistence;

// The response cache in PostgreSQL: slower than memory, but survives restarts and is shared between copies.
public sealed class ResponseCache : IResponseCache
{
    private readonly GatewayDbContext _db;

    public ResponseCache(GatewayDbContext db) => _db = db;

    // Tenant is already in the key; checking it again is a second lock on the same door.
    public Task<CacheEntry?> GetAsync(string key, Guid tenantId, DateTimeOffset now, CancellationToken ct)
        => _db.CacheEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Key == key && e.TenantId == tenantId && e.ExpiresAt > now, ct);

    public async Task SetAsync(CacheEntry entry, CancellationToken ct)
    {
        // Upsert: insert, or replace an old (expired) entry with the same key. Each {..} is a SQL parameter.
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cache_entry (key, tenant_id, response_json, input_tokens, output_tokens, original_cost, expires_at, created_at)
            VALUES ({entry.Key}, {entry.TenantId}, {entry.ResponseJson}, {entry.InputTokens}, {entry.OutputTokens},
                    {entry.OriginalCost}, {entry.ExpiresAt}, {entry.CreatedAt})
            ON CONFLICT (key) DO UPDATE
            SET response_json = EXCLUDED.response_json,
                input_tokens  = EXCLUDED.input_tokens,
                output_tokens = EXCLUDED.output_tokens,
                original_cost = EXCLUDED.original_cost,
                expires_at    = EXCLUDED.expires_at,
                created_at    = EXCLUDED.created_at
            """, ct);
    }
}
