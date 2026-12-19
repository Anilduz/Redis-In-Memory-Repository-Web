using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using RedisCacheDemo;
using RedisCacheDemo.Caching;
using RedisCacheDemo.Data;
using RedisCacheDemo.Endpoints;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<CachingOptions>(builder.Configuration.GetSection("Caching"));
builder.Services.Configure<DatabaseOptions>(builder.Configuration.GetSection("Database"));
var caching = builder.Configuration.GetSection("Caching").Get<CachingOptions>() ?? new CachingOptions();

// --- Database (SQLite through EF Core) --------------------------------------------------------
builder.Services.AddDbContextFactory<CatalogDbContext>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("catalog") ?? "Data Source=catalog.db"));
builder.Services.AddSingleton<ProductStore>();

// --- Caches -----------------------------------------------------------------------------------
var redisConnection = builder.Configuration.GetConnectionString("redis");
if (string.IsNullOrEmpty(redisConnection))
{
    // No Redis: everything still works on a single instance, with in-process stores.
    builder.Services.AddDistributedMemoryCache();
    builder.Services.AddOutputCache(ConfigureOutputCache);
}
else
{
    // One multiplexer shared by IDistributedCache, the output cache store and pub/sub.
    var multiplexer = new Lazy<IConnectionMultiplexer>(() => ConnectionMultiplexer.Connect(redisConnection));
    builder.Services.AddSingleton(_ => multiplexer.Value);

    builder.Services.AddStackExchangeRedisCache(o =>
    {
        o.InstanceName = caching.InstanceName;
        o.ConnectionMultiplexerFactory = () => Task.FromResult(multiplexer.Value);
    });
    builder.Services.AddStackExchangeRedisOutputCache(o =>
    {
        o.InstanceName = caching.InstanceName + "output:";
        o.ConnectionMultiplexerFactory = () => Task.FromResult(multiplexer.Value);
    });
    builder.Services.AddOutputCache(ConfigureOutputCache);
    builder.Services.AddHostedService<InvalidationSubscriber>();
}

// HybridCache picks up the registered IDistributedCache (Redis) as its L2 automatically.
builder.Services.AddHybridCache(o =>
{
    o.DefaultEntryOptions = new()
    {
        Expiration = caching.Expiration,
        LocalCacheExpiration = caching.LocalExpiration,
    };
});

builder.Services.AddSingleton<CacheMetrics>();
builder.Services.AddSingleton<CacheAsideProductService>();
builder.Services.AddSingleton<HybridProductService>();
builder.Services.AddSingleton<CacheInvalidator>();

// --- Telemetry --------------------------------------------------------------------------------
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("redis-cache-demo"))
    .WithMetrics(m =>
    {
        m.AddMeter(CacheMetrics.MeterName)
         .AddAspNetCoreInstrumentation()
         .AddPrometheusExporter();
        if (builder.Configuration.GetValue<bool>("Telemetry:ConsoleExporter"))
        {
            m.AddConsoleExporter();
        }
    });

var app = builder.Build();

await CatalogDbContext.SeedAsync(app.Services.GetRequiredService<IDbContextFactory<CatalogDbContext>>());

app.UseMiddleware<OutputCacheProbeMiddleware>();
app.UseOutputCache();

app.MapProductEndpoints();
app.MapPrometheusScrapingEndpoint("/metrics");

app.Run();

void ConfigureOutputCache(Microsoft.AspNetCore.OutputCaching.OutputCacheOptions o) =>
    o.AddPolicy(ProductEndpoints.OutputPolicy, b => b
        .Expire(caching.Expiration)
        .SetVaryByRouteValue("id")
        .Tag(CacheKeys.ProductsTag)
        .AddPolicy<ProductTagPolicy>());

public partial class Program;
