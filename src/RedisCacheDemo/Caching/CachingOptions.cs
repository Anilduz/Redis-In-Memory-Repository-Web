namespace RedisCacheDemo.Caching;

public sealed class CachingOptions
{
    /// <summary>Prefix for every Redis key and the pub/sub channel, so several apps can share one Redis.</summary>
    public string InstanceName { get; set; } = "redis-cache-demo:";

    public TimeSpan Expiration { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long HybridCache keeps an entry in process memory (L1).</summary>
    public TimeSpan LocalExpiration { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Broadcast invalidations over Redis pub/sub so other instances drop their L1 copy.
    /// Turn it off to watch a second instance serve stale data until L1 expires.
    /// </summary>
    public bool PublishInvalidations { get; set; } = true;
}

public static class Strategies
{
    public const string CacheAside = "aside";
    public const string Hybrid = "hybrid";
    public const string Output = "output";

    public static readonly string[] All = [CacheAside, Hybrid, Output];
}

public static class CacheKeys
{
    public static string Aside(int id) => $"aside:product:{id}";
    public static string Hybrid(int id) => $"hybrid:product:{id}";
    public static string ProductTag(int id) => $"product:{id}";
    public const string ProductsTag = "products";
}
