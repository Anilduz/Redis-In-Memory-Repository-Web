using Microsoft.EntityFrameworkCore;

namespace RedisCacheDemo.Data;

public sealed class DatabaseOptions
{
    /// <summary>Extra delay added to every read so the cost of a cache miss is obvious.</summary>
    public int SimulatedLatencyMs { get; set; } = 200;
}

/// <summary>
/// The "slow database". Every read goes to SQLite through EF Core and is counted, so tests and
/// the stampede endpoint can prove how many times a strategy actually reached the database.
/// </summary>
public sealed class ProductStore(IDbContextFactory<CatalogDbContext> factory, CacheMetrics metrics, Microsoft.Extensions.Options.IOptionsMonitor<DatabaseOptions> options)
{
    private long _reads;

    public long Reads => Interlocked.Read(ref _reads);

    public TimeSpan? LatencyOverride { get; set; }

    private TimeSpan Latency => LatencyOverride ?? TimeSpan.FromMilliseconds(options.CurrentValue.SimulatedLatencyMs);

    public async Task<Product?> FindAsync(int id, string strategy, CancellationToken ct)
    {
        Interlocked.Increment(ref _reads);
        metrics.DatabaseRead(strategy);

        if (Latency > TimeSpan.Zero)
        {
            await Task.Delay(Latency, ct);
        }

        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
    }

    public async Task<bool> UpdateAsync(Product product, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.Products
            .Where(p => p.Id == product.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Name, product.Name)
                .SetProperty(p => p.Price, product.Price), ct);
        return rows > 0;
    }
}
