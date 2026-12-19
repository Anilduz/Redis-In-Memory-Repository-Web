using System.Net.Http.Json;
using System.Text.Json;
using RedisCacheDemo.Caching;
using RedisCacheDemo.Endpoints;
using StackExchange.Redis;

namespace RedisCacheDemo.Tests;

/// <summary>
/// Real Redis in a container, and usually two API instances sharing it (plus one SQLite file),
/// the way the app would run behind a load balancer.
/// </summary>
[Collection(RedisCollection.Name)]
public sealed class RedisIntegrationTests(RedisFixture redis) : IDisposable
{
    private readonly string _prefix = RedisFixture.NewPrefix();
    private readonly string _database = TestApp.NewDatabaseFile();
    private readonly List<TestApp> _apps = [];

    private TestApp Instance(bool publishInvalidations = true)
    {
        var app = new TestApp(redis.ConnectionString, _database, _prefix, latencyMs: 50, publishInvalidations);
        _apps.Add(app);
        return app;
    }

    [Fact]
    public async Task Cache_aside_entry_lives_in_redis_under_the_instance_prefix()
    {
        var app = Instance();

        await app.GetAsync(Strategies.CacheAside, 1);

        var key = (RedisKey)(_prefix + CacheKeys.Aside(1));
        Assert.True(await redis.Connection.GetDatabase().KeyExistsAsync(key));
        Assert.True(await redis.Connection.GetDatabase().KeyTimeToLiveAsync(key) is { TotalMinutes: > 0 });
    }

    [Theory]
    [InlineData(Strategies.CacheAside)]
    [InlineData(Strategies.Hybrid)]
    public async Task Second_instance_is_served_from_redis_without_reading_the_database(string strategy)
    {
        var a = Instance();
        var b = Instance();

        Assert.Equal("database", (await a.GetAsync(strategy, 2)).Source);
        Assert.Equal("cache", (await b.GetAsync(strategy, 2)).Source);
        Assert.Equal(0, b.Store.Reads);
    }

    [Fact]
    public async Task Output_cache_is_shared_through_redis()
    {
        var a = Instance();
        var b = Instance();

        var first = await a.Client.GetAsync("/output/products/3");
        var second = await b.Client.GetAsync("/output/products/3");

        Assert.Equal("MISS", first.Headers.GetValues("X-Cache").Single());
        Assert.Equal("HIT", second.Headers.GetValues("X-Cache").Single());
        Assert.Equal(0, b.Store.Reads);
    }

    [Fact]
    public async Task Update_on_one_instance_drops_hybrid_l1_on_the_other_via_pubsub()
    {
        var a = Instance();
        var b = Instance();
        await a.GetAsync(Strategies.Hybrid, 4);
        await b.GetAsync(Strategies.Hybrid, 4);                     // now in B's L1

        await a.Client.PutAsJsonAsync("/products/4", new { name = "Renamed on A", price = 9m });

        var seen = await Eventually(async () => (await b.GetAsync(Strategies.Hybrid, 4)).Product.Name, "Renamed on A");
        Assert.Equal("Renamed on A", seen);
    }

    [Fact]
    public async Task Without_pubsub_the_other_instance_keeps_serving_its_stale_l1_copy()
    {
        var a = Instance(publishInvalidations: false);
        var b = Instance(publishInvalidations: false);
        var original = (await a.GetAsync(Strategies.Hybrid, 5)).Product.Name;
        await b.GetAsync(Strategies.Hybrid, 5);

        await a.Client.PutAsJsonAsync("/products/5", new { name = "Renamed on A", price = 9m });
        await Task.Delay(500);

        Assert.Equal("Renamed on A", (await a.GetAsync(Strategies.Hybrid, 5)).Product.Name);
        Assert.Equal(original, (await b.GetAsync(Strategies.Hybrid, 5)).Product.Name);
    }

    [Fact]
    public async Task Update_evicts_cache_aside_and_output_entries_for_every_instance()
    {
        var a = Instance();
        var b = Instance();
        await b.GetAsync(Strategies.CacheAside, 6);
        await b.Client.GetAsync("/output/products/6");

        await a.Client.PutAsJsonAsync("/products/6", new { name = "Fresh", price = 3m });

        Assert.Equal("Fresh", (await b.GetAsync(Strategies.CacheAside, 6)).Product.Name);
        Assert.Equal("Fresh", (await b.GetAsync(Strategies.Output, 6)).Product.Name);
    }

    [Theory]
    [InlineData(Strategies.CacheAside, 30)]
    [InlineData(Strategies.Hybrid, 1)]
    public async Task Stampede_against_real_redis(string strategy, int expectedReads)
    {
        var app = Instance();

        var response = await app.Client.PostAsync($"/stampede/{strategy}?requests=30&productId=7", null);
        var result = await response.Content.ReadFromJsonAsync<StampedeResult>();

        Assert.Equal(expectedReads, result!.DatabaseReads);
    }

    [Fact]
    public async Task Stats_show_the_redis_connection()
    {
        var app = Instance();

        using var stats = JsonDocument.Parse(await app.Client.GetStringAsync("/stats"));
        var info = stats.RootElement.GetProperty("redis");

        Assert.Equal("redis", info.GetProperty("mode").GetString());
        Assert.True(info.GetProperty("connected").GetBoolean());
    }

    private static async Task<T> Eventually<T>(Func<Task<T>> probe, T expected, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        T value;
        while (!Equals(value = await probe(), expected) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        return value;
    }

    public void Dispose()
    {
        foreach (var app in _apps)
        {
            app.Dispose();
        }
    }
}
