using System.Diagnostics;
using Microsoft.Extensions.Caching.Hybrid;
using RedisCacheDemo.Data;

namespace RedisCacheDemo.Caching;

/// <summary>
/// HybridCache: in-process L1 in front of Redis L2, with built-in stampede protection
/// (concurrent callers for the same key share one factory call) and tag-based invalidation.
/// </summary>
public sealed class HybridProductService(ProductStore store, HybridCache cache, CacheMetrics metrics)
{
    public async Task<ProductResult?> GetAsync(int id, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var loaded = false;

        var product = await cache.GetOrCreateAsync(
            CacheKeys.Hybrid(id),
            async token =>
            {
                loaded = true;
                return await store.FindAsync(id, Strategies.Hybrid, token);
            },
            tags: [CacheKeys.ProductsTag, CacheKeys.ProductTag(id)],
            cancellationToken: ct);

        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        metrics.Lookup(Strategies.Hybrid, hit: !loaded, elapsed);

        // A null is cached too (negative caching), which protects the database from repeated lookups of missing ids.
        return product is null ? null : new ProductResult(product, Strategies.Hybrid, loaded ? "database" : "cache", Math.Round(elapsed, 3));
    }
}
