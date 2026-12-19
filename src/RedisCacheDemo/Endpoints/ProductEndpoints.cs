using System.Diagnostics;
using Microsoft.AspNetCore.OutputCaching;
using RedisCacheDemo.Caching;
using RedisCacheDemo.Data;
using StackExchange.Redis;

namespace RedisCacheDemo.Endpoints;

public sealed record ProductUpdate(string Name, decimal Price);

public sealed record StampedeResult(string Strategy, int Requests, long DatabaseReads, int ServedFromCache, double ElapsedMs);

public static class ProductEndpoints
{
    public const string OutputPolicy = "product";

    public static IEndpointRouteBuilder MapProductEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/", () => Results.Redirect("/stats")).ExcludeFromDescription();

        // Same product, three caching strategies.
        app.MapGet("/aside/products/{id:int}", async (int id, CacheAsideProductService service, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } result ? Results.Ok(result) : Results.NotFound());

        app.MapGet("/hybrid/products/{id:int}", async (int id, HybridProductService service, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } result ? Results.Ok(result) : Results.NotFound());

        app.MapGet("/output/products/{id:int}", async (int id, HttpContext http, ProductStore store, CancellationToken ct) =>
        {
            http.Items[OutputCacheProbeMiddleware.ExecutedKey] = true;
            var started = Stopwatch.GetTimestamp();
            var product = await store.FindAsync(id, Strategies.Output, ct);
            return product is null
                ? Results.NotFound()
                : Results.Ok(new ProductResult(product, Strategies.Output, "database", Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 3)));
        }).CacheOutput(OutputPolicy);

        // Writes go to the database, then every strategy is invalidated.
        app.MapPut("/products/{id:int}", async (int id, ProductUpdate update, ProductStore store, CacheInvalidator invalidator, CancellationToken ct) =>
        {
            if (!await store.UpdateAsync(new Product(id, update.Name, update.Price), ct))
            {
                return Results.NotFound();
            }

            await invalidator.InvalidateProductAsync(id, ct);
            return Results.NoContent();
        });

        app.MapDelete("/cache/products/{id:int}", async (int id, CacheInvalidator invalidator, CancellationToken ct) =>
        {
            await invalidator.InvalidateProductAsync(id, ct);
            return Results.NoContent();
        });

        // Fires N concurrent reads at a cold key and reports how many reached the database.
        app.MapPost("/stampede/{strategy}", async (string strategy, int? requests, int? productId,
            CacheAsideProductService aside, HybridProductService hybrid, CacheInvalidator invalidator, ProductStore store, CancellationToken ct) =>
        {
            Func<int, CancellationToken, Task<ProductResult?>>? read = strategy switch
            {
                Strategies.CacheAside => aside.GetAsync,
                Strategies.Hybrid => hybrid.GetAsync,
                _ => null,
            };
            if (read is null)
            {
                return Results.BadRequest(new { error = $"strategy must be '{Strategies.CacheAside}' or '{Strategies.Hybrid}' (output caching is measured over HTTP, see load/)" });
            }

            var n = Math.Clamp(requests ?? 50, 1, 1000);
            var id = productId ?? 1;
            await invalidator.InvalidateProductAsync(id, ct);

            var readsBefore = store.Reads;
            var started = Stopwatch.GetTimestamp();
            var results = await Task.WhenAll(Enumerable.Range(0, n).Select(_ => Task.Run(() => read(id, ct), ct)));

            return Results.Ok(new StampedeResult(
                strategy,
                n,
                store.Reads - readsBefore,
                results.Count(r => r?.Source == "cache"),
                Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1)));
        });

        app.MapGet("/stats", async (CacheMetrics metrics, ProductStore store, IServiceProvider sp) =>
        {
            var redis = sp.GetService<IConnectionMultiplexer>();
            object redisInfo = redis is null
                ? new { mode = "disabled (in-memory fallback)" }
                : new { mode = "redis", connected = redis.IsConnected, endpoints = redis.GetEndPoints().Select(e => e.ToString()), ping = await PingAsync(redis) };

            return Results.Ok(new { strategies = metrics.Snapshot(), totalDatabaseReads = store.Reads, redis = redisInfo });
        });

        app.MapPost("/stats/reset", (CacheMetrics metrics) =>
        {
            metrics.Reset();
            return Results.NoContent();
        });

        return app;
    }

    private static async Task<double?> PingAsync(IConnectionMultiplexer redis)
    {
        try
        {
            return Math.Round((await redis.GetDatabase().PingAsync()).TotalMilliseconds, 3);
        }
        catch (RedisException)
        {
            return null;
        }
    }
}
