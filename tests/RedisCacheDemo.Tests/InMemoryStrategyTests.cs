using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RedisCacheDemo.Caching;
using RedisCacheDemo.Endpoints;

namespace RedisCacheDemo.Tests;

/// <summary>Single instance, no Redis: in-process stores behind the same three strategies.</summary>
public sealed class InMemoryStrategyTests : IDisposable
{
    private readonly TestApp _app = new();

    [Theory]
    [InlineData(Strategies.CacheAside)]
    [InlineData(Strategies.Hybrid)]
    [InlineData(Strategies.Output)]
    public async Task Second_read_does_not_touch_the_database(string strategy)
    {
        var first = await _app.Client.GetAsync($"/{strategy}/products/2");
        var second = await _app.Client.GetAsync($"/{strategy}/products/2");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(1, _app.Store.Reads);
    }

    [Theory]
    [InlineData(Strategies.CacheAside)]
    [InlineData(Strategies.Hybrid)]
    public async Task Response_says_where_the_value_came_from(string strategy)
    {
        var first = await _app.GetAsync(strategy, 3);
        var second = await _app.GetAsync(strategy, 3);

        Assert.Equal("database", first.Source);
        Assert.Equal("cache", second.Source);
        Assert.True(second.ElapsedMs < first.ElapsedMs);
    }

    [Fact]
    public async Task Output_cache_marks_hits_with_a_header()
    {
        var first = await _app.Client.GetAsync("/output/products/4");
        var second = await _app.Client.GetAsync("/output/products/4");

        Assert.Equal("MISS", first.Headers.GetValues("X-Cache").Single());
        Assert.Equal("HIT", second.Headers.GetValues("X-Cache").Single());
    }

    [Theory]
    [InlineData(Strategies.CacheAside)]
    [InlineData(Strategies.Hybrid)]
    [InlineData(Strategies.Output)]
    public async Task Update_invalidates_so_the_next_read_is_fresh(string strategy)
    {
        await _app.GetAsync(strategy, 1);

        var put = await _app.Client.PutAsJsonAsync("/products/1", new { name = "Updated", price = 1m });
        var after = await _app.GetAsync(strategy, 1);

        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        Assert.Equal("Updated", after.Product.Name);
        Assert.Equal(1m, after.Product.Price);
        Assert.Equal(2, _app.Store.Reads);
    }

    [Fact]
    public async Task Tag_eviction_only_drops_the_updated_product()
    {
        await _app.GetAsync(Strategies.Output, 5);
        await _app.GetAsync(Strategies.Output, 6);

        await _app.Client.PutAsJsonAsync("/products/5", new { name = "Changed", price = 2m });
        await _app.GetAsync(Strategies.Output, 6);

        Assert.Equal(2, _app.Store.Reads);   // product 6 was still cached
    }

    [Fact]
    public async Task Updating_a_missing_product_returns_404()
    {
        var put = await _app.Client.PutAsJsonAsync("/products/999", new { name = "x", price = 1m });
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
    }

    [Theory]
    [InlineData(Strategies.CacheAside, 2)]   // misses are not cached
    [InlineData(Strategies.Output, 2)]       // only 200 responses are cached
    [InlineData(Strategies.Hybrid, 1)]       // HybridCache caches the null (negative caching)
    public async Task Unknown_product_returns_404(string strategy, int expectedReads)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _app.Client.GetAsync($"/{strategy}/products/999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _app.Client.GetAsync($"/{strategy}/products/999")).StatusCode);
        Assert.Equal(expectedReads, _app.Store.Reads);
    }

    [Fact]
    public async Task Manual_eviction_forces_a_reload()
    {
        await _app.GetAsync(Strategies.Hybrid, 7);
        await _app.Client.DeleteAsync("/cache/products/7");

        Assert.Equal("database", (await _app.GetAsync(Strategies.Hybrid, 7)).Source);
    }

    [Fact]
    public async Task Stats_report_hits_misses_and_database_reads_per_strategy()
    {
        await _app.GetAsync(Strategies.CacheAside, 1);
        await _app.GetAsync(Strategies.CacheAside, 1);
        await _app.GetAsync(Strategies.CacheAside, 1);
        await _app.Client.GetAsync("/output/products/1");
        await _app.Client.GetAsync("/output/products/1");

        using var stats = JsonDocument.Parse(await _app.Client.GetStringAsync("/stats"));
        var aside = stats.RootElement.GetProperty("strategies").GetProperty("aside");
        var output = stats.RootElement.GetProperty("strategies").GetProperty("output");

        Assert.Equal(2, aside.GetProperty("hits").GetInt64());
        Assert.Equal(1, aside.GetProperty("misses").GetInt64());
        Assert.Equal(1, aside.GetProperty("databaseReads").GetInt64());
        Assert.Equal(0.6667, aside.GetProperty("hitRatio").GetDouble());
        Assert.Equal(1, output.GetProperty("hits").GetInt64());
        Assert.Equal(2, stats.RootElement.GetProperty("totalDatabaseReads").GetInt64());
        Assert.Equal("disabled (in-memory fallback)", stats.RootElement.GetProperty("redis").GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Prometheus_endpoint_exposes_cache_counters()
    {
        await _app.GetAsync(Strategies.Hybrid, 1);
        await _app.GetAsync(Strategies.Hybrid, 1);

        var metrics = await _app.Client.GetStringAsync("/metrics");

        Assert.Contains("cache_lookups_total", metrics);
        Assert.Contains("strategy=\"hybrid\"", metrics);
        Assert.Contains("cache_database_reads_total", metrics);
    }

    public void Dispose() => _app.Dispose();
}
