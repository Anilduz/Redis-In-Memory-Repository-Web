using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using RedisCacheDemo.Data;

namespace RedisCacheDemo.Caching;

public sealed record ProductResult(Product Product, string Strategy, string Source, double ElapsedMs);

/// <summary>
/// Classic cache-aside on top of IDistributedCache: read Redis, on a miss read the database and
/// write the value back. Deliberately naive: N concurrent misses mean N database reads.
/// </summary>
public sealed class CacheAsideProductService(ProductStore store, IDistributedCache cache, CacheMetrics metrics, IOptions<CachingOptions> options)
{
    public async Task<ProductResult?> GetAsync(int id, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();

        if (await cache.GetAsync(CacheKeys.Aside(id), ct) is { } cached)
        {
            var hit = JsonSerializer.Deserialize<Product>(cached)!;
            return Done(hit, "cache");
        }

        var product = await store.FindAsync(id, Strategies.CacheAside, ct);
        if (product is null)
        {
            metrics.Lookup(Strategies.CacheAside, hit: false, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return null;   // not-found is not cached
        }

        await cache.SetAsync(CacheKeys.Aside(id), JsonSerializer.SerializeToUtf8Bytes(product), new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = options.Value.Expiration,
            SlidingExpiration = TimeSpan.FromMinutes(2),
        }, ct);
        return Done(product, "database");

        ProductResult Done(Product p, string source)
        {
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            metrics.Lookup(Strategies.CacheAside, source == "cache", elapsed);
            return new ProductResult(p, Strategies.CacheAside, source, Math.Round(elapsed, 3));
        }
    }
}
