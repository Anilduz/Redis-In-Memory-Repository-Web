using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace RedisCacheDemo.Caching;

/// <summary>
/// Removes a product from every strategy at once. Redis-backed entries (cache-aside, HybridCache L2,
/// output cache) are shared, but HybridCache L1 lives in each process, so other instances are told
/// over Redis pub/sub to drop their local copy.
/// </summary>
public sealed class CacheInvalidator(
    IDistributedCache distributedCache,
    HybridCache hybridCache,
    IOutputCacheStore outputCacheStore,
    IOptions<CachingOptions> options,
    ILogger<CacheInvalidator> logger,
    IConnectionMultiplexer? redis = null)
{
    /// <summary>Identifies this process so it can ignore its own broadcasts.</summary>
    public string InstanceId { get; } = Guid.NewGuid().ToString("N")[..12];

    public RedisChannel Channel => RedisChannel.Literal(options.Value.InstanceName + "invalidate");

    public async Task InvalidateProductAsync(int id, CancellationToken ct)
    {
        var tag = CacheKeys.ProductTag(id);

        await distributedCache.RemoveAsync(CacheKeys.Aside(id), ct);
        await hybridCache.RemoveByTagAsync(tag, ct);
        await outputCacheStore.EvictByTagAsync(tag, ct);

        if (redis is not null && options.Value.PublishInvalidations)
        {
            var receivers = await redis.GetSubscriber().PublishAsync(Channel, $"{InstanceId}|{tag}");
            logger.LogInformation("Invalidated {Tag}, notified {Receivers} subscriber(s)", tag, receivers);
        }
    }

    /// <summary>Called when another instance broadcasts an invalidation.</summary>
    public async Task OnRemoteInvalidationAsync(string message)
    {
        var parts = message.Split('|', 2);
        if (parts.Length != 2 || parts[0] == InstanceId)
        {
            return;
        }

        logger.LogInformation("Remote invalidation of {Tag} from instance {Instance}", parts[1], parts[0]);
        await hybridCache.RemoveByTagAsync(parts[1]);
    }
}

/// <summary>Subscribes to the invalidation channel for the lifetime of the app.</summary>
public sealed class InvalidationSubscriber(CacheInvalidator invalidator, IConnectionMultiplexer redis) : IHostedService
{
    private ChannelMessageQueue? _queue;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _queue = await redis.GetSubscriber().SubscribeAsync(invalidator.Channel);
        _queue.OnMessage(message => invalidator.OnRemoteInvalidationAsync(message.Message!));
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_queue is null)
        {
            return;
        }

        try
        {
            await _queue.UnsubscribeAsync();
        }
        catch (ObjectDisposedException)
        {
            // The shared multiplexer can already be gone during shutdown; nothing left to unsubscribe from.
        }
    }
}
