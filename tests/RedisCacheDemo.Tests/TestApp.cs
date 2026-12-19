using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using RedisCacheDemo.Caching;
using RedisCacheDemo.Data;

namespace RedisCacheDemo.Tests;

/// <summary>
/// One running instance of the API. Several instances can share a SQLite file and a Redis,
/// which is how the multi-instance tests simulate a scaled-out deployment.
/// </summary>
public sealed class TestApp : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;

    public TestApp(
        string? redis = null,
        string? databaseFile = null,
        string? instanceName = null,
        int latencyMs = 50,
        bool publishInvalidations = true)
    {
        DatabaseFile = databaseFile ?? NewDatabaseFile();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:redis", redis ?? "");
            b.UseSetting("ConnectionStrings:catalog", $"Data Source={DatabaseFile}");
            b.UseSetting("Caching:InstanceName", instanceName ?? "redis-cache-demo:");
            b.UseSetting("Caching:PublishInvalidations", publishInvalidations.ToString());
            b.UseSetting("Database:SimulatedLatencyMs", latencyMs.ToString());
        });
        Client = _factory.CreateClient();
    }

    public string DatabaseFile { get; }

    public HttpClient Client { get; }

    public ProductStore Store => _factory.Services.GetRequiredService<ProductStore>();

    public T Service<T>() where T : notnull => _factory.Services.GetRequiredService<T>();

    public async Task<ProductResult> GetAsync(string strategy, int id) =>
        (await Client.GetFromJsonAsync<ProductResult>($"/{strategy}/products/{id}"))!;

    public static string NewDatabaseFile() => Path.Combine(Path.GetTempPath(), $"catalog-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Client.Dispose();
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        try { File.Delete(DatabaseFile); } catch (IOException) { }
    }
}
