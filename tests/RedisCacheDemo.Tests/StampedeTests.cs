using System.Net.Http.Json;
using RedisCacheDemo.Caching;
using RedisCacheDemo.Endpoints;

namespace RedisCacheDemo.Tests;

/// <summary>
/// A cold key hit by many requests at once. Naive cache-aside lets every one of them through to
/// the database; HybridCache and output caching coalesce them into a single load.
/// </summary>
public sealed class StampedeTests : IDisposable
{
    private const int Concurrency = 40;
    private readonly TestApp _app = new(latencyMs: 200);

    [Fact]
    public async Task Naive_cache_aside_sends_every_concurrent_miss_to_the_database()
    {
        var result = await Stampede(Strategies.CacheAside);

        Assert.Equal(Concurrency, result.DatabaseReads);
        Assert.Equal(0, result.ServedFromCache);
    }

    [Fact]
    public async Task HybridCache_loads_once_and_shares_the_result()
    {
        var result = await Stampede(Strategies.Hybrid);

        Assert.Equal(1, result.DatabaseReads);
        Assert.Equal(Concurrency - 1, result.ServedFromCache);
    }

    [Fact]
    public async Task Output_cache_locks_concurrent_requests_for_the_same_response()
    {
        await _app.Client.DeleteAsync("/cache/products/1");

        var responses = await Task.WhenAll(Enumerable.Range(0, Concurrency)
            .Select(_ => _app.Client.GetAsync("/output/products/1")));

        Assert.All(responses, r => r.EnsureSuccessStatusCode());
        Assert.Equal(1, _app.Store.Reads);
    }

    [Fact]
    public async Task Stampede_endpoint_rejects_unknown_strategies()
    {
        var response = await _app.Client.PostAsync("/stampede/nope", null);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<StampedeResult> Stampede(string strategy)
    {
        var response = await _app.Client.PostAsync($"/stampede/{strategy}?requests={Concurrency}", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<StampedeResult>())!;
    }

    public void Dispose() => _app.Dispose();
}
