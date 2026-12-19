using RedisCacheDemo;

var builder = WebApplication.CreateBuilder(args);

var redis = builder.Configuration.GetConnectionString("redis");
if (string.IsNullOrEmpty(redis))
{
    // Lets the app (and tests) run without Redis; behaviour is identical on a single instance.
    builder.Services.AddDistributedMemoryCache();
}
else
{
    builder.Services.AddStackExchangeRedisCache(o =>
    {
        o.Configuration = redis;
        o.InstanceName = "redis-cache-demo:";
    });
}

builder.Services.AddSingleton<ProductRepository>();
builder.Services.AddScoped<ProductService>();

var app = builder.Build();

app.MapGet("/", () => Results.Redirect("/products/1"));

app.MapGet("/products/{id:int}", async (int id, ProductService service, CancellationToken ct) =>
    await service.GetAsync(id, ct) is { } result ? Results.Ok(result) : Results.NotFound());

app.MapPut("/products/{id:int}", async (int id, ProductUpdate update, ProductService service, CancellationToken ct) =>
{
    await service.UpdateAsync(new Product(id, update.Name, update.Price), ct);
    return Results.NoContent();
});

app.MapDelete("/cache/products/{id:int}", async (int id, ProductService service, CancellationToken ct) =>
{
    await service.EvictAsync(id, ct);
    return Results.NoContent();
});

app.Run();

public sealed record ProductUpdate(string Name, decimal Price);

public partial class Program;
