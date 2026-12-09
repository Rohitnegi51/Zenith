using LlmGateway.Domain.Entities;

namespace LlmGateway.Application.Abstractions;

// Saved answers, looked up by the cache key (see CacheKeyBuilder).
public interface IResponseCache
{
    // The saved answer for this key and tenant, or null if there is none or it has expired.
    Task<CacheEntry?> GetAsync(string key, Guid tenantId, DateTimeOffset now, CancellationToken ct);

    // Save (or replace) an answer.
    Task SetAsync(CacheEntry entry, CancellationToken ct);
}
