using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;

namespace RedisCacheDemo;

public sealed record Product(int Id, string Name, decimal Price);

public sealed record ProductResult(Product Product, string Source, double ElapsedMs);

/// <summary>Stands in for a database: every read is deliberately slow.</summary>
public sealed class ProductRepository
{
    private readonly ConcurrentDictionary<int, Product> _products = new(new Dictionary<int, Product>
    {
        [1] = new(1, "Mechanical keyboard", 2499),
        [2] = new(2, "Wireless mouse", 899),
        [3] = new(3, "27\" monitor", 8999),
    });

    public TimeSpan Latency { get; set; } = TimeSpan.FromMilliseconds(300);

    public int Reads;

    public async Task<Product?> FindAsync(int id, CancellationToken ct)
    {
        Interlocked.Increment(ref Reads);
        await Task.Delay(Latency, ct);
        return _products.GetValueOrDefault(id);
    }

    public Task UpdateAsync(Product product)
    {
        _products[product.Id] = product;
        return Task.CompletedTask;
    }
}

/// <summary>
/// Cache-aside: read from Redis first; on a miss, load from the database and populate the cache.
/// Writes go to the database and evict the cached entry so the next read is fresh.
/// </summary>
public sealed class ProductService(ProductRepository repository, IDistributedCache cache)
{
    private static readonly DistributedCacheEntryOptions Ttl = new()
    {
        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10),
        SlidingExpiration = TimeSpan.FromMinutes(2),
    };

    private static string Key(int id) => $"product:{id}";

    public async Task<ProductResult?> GetAsync(int id, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();

        if (await cache.GetStringAsync(Key(id), ct) is { } cached)
        {
            return new(JsonSerializer.Deserialize<Product>(cached)!, "cache", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        var product = await repository.FindAsync(id, ct);
        if (product is null)
        {
            return null;
        }

        await cache.SetStringAsync(Key(id), JsonSerializer.Serialize(product), Ttl, ct);
        return new(product, "database", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    public async Task UpdateAsync(Product product, CancellationToken ct)
    {
        await repository.UpdateAsync(product);
        await cache.RemoveAsync(Key(product.Id), ct);
    }

    public Task EvictAsync(int id, CancellationToken ct) => cache.RemoveAsync(Key(id), ct);
}
