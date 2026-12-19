using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace RedisCacheDemo.Tests;

public sealed class CacheAsideTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory = new WebApplicationFactory<Program>()
        .WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:redis", ""));   // in-memory IDistributedCache

    private ProductRepository Repository => _factory.Services.GetRequiredService<ProductRepository>();

    [Fact]
    public async Task Second_read_is_served_from_cache_without_touching_the_database()
    {
        Repository.Latency = TimeSpan.FromMilliseconds(50);
        var client = _factory.CreateClient();

        var first = await client.GetFromJsonAsync<ProductResult>("/products/2");
        var second = await client.GetFromJsonAsync<ProductResult>("/products/2");

        Assert.Equal("database", first!.Source);
        Assert.Equal("cache", second!.Source);
        Assert.Equal(1, Repository.Reads);
        Assert.True(second.ElapsedMs < first.ElapsedMs);
    }

    [Fact]
    public async Task Update_evicts_so_the_next_read_returns_fresh_data()
    {
        Repository.Latency = TimeSpan.Zero;
        var client = _factory.CreateClient();
        await client.GetAsync("/products/1");

        await client.PutAsJsonAsync("/products/1", new { name = "Updated", price = 1m });
        var after = await client.GetFromJsonAsync<ProductResult>("/products/1");

        Assert.Equal("database", after!.Source);
        Assert.Equal("Updated", after.Product.Name);
    }

    [Fact]
    public async Task Unknown_product_returns_404_and_is_not_cached()
    {
        Repository.Latency = TimeSpan.Zero;
        var client = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/products/999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/products/999")).StatusCode);
        Assert.Equal(2, Repository.Reads);
    }

    public void Dispose() => _factory.Dispose();
}
