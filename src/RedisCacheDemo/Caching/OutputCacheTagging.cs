using Microsoft.AspNetCore.OutputCaching;

namespace RedisCacheDemo.Caching;

/// <summary>Adds a per-product tag (product:{id}) so a write can evict exactly one cached response.</summary>
public sealed class ProductTagPolicy : IOutputCachePolicy
{
    public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        if (context.HttpContext.Request.RouteValues.TryGetValue("id", out var id) && id is not null)
        {
            context.Tags.Add(CacheKeys.ProductTag(int.Parse(id.ToString()!)));
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;

    public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;
}

/// <summary>
/// Output cache short-circuits the endpoint on a hit, so hits are counted here, around it:
/// if the endpoint never ran, the response came from the cache.
/// </summary>
public sealed class OutputCacheProbeMiddleware(RequestDelegate next, CacheMetrics metrics)
{
    public const string ExecutedKey = "output-cache-endpoint-executed";

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/output", StringComparison.OrdinalIgnoreCase) || !HttpMethods.IsGet(context.Request.Method))
        {
            await next(context);
            return;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["X-Cache"] = context.Items.ContainsKey(ExecutedKey) ? "MISS" : "HIT";
            return Task.CompletedTask;
        });

        await next(context);

        if (context.Response.StatusCode == StatusCodes.Status200OK)
        {
            metrics.Lookup(Strategies.Output, hit: !context.Items.ContainsKey(ExecutedKey),
                System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}
