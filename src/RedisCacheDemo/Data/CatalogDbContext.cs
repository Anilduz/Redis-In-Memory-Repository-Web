using System.ComponentModel;
using Microsoft.EntityFrameworkCore;

namespace RedisCacheDemo.Data;

/// <summary>
/// Marked immutable so HybridCache can hand out the same L1 instance instead of
/// deserializing a fresh copy on every hit.
/// </summary>
[ImmutableObject(true)]
public sealed record Product(int Id, string Name, decimal Price);

public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Product>(e =>
        {
            e.ToTable("products");
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Name).HasMaxLength(200);
        });
    }

    public static async Task SeedAsync(IDbContextFactory<CatalogDbContext> factory, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await db.Database.EnsureCreatedAsync(ct);
        if (await db.Products.AnyAsync(ct))
        {
            return;
        }

        string[] items = ["Mechanical keyboard", "Wireless mouse", "27\" monitor", "USB-C dock", "Webcam", "Headset", "Laptop stand", "Desk mat"];
        db.Products.AddRange(Enumerable.Range(1, 100).Select(i =>
            new Product(i, $"{items[(i - 1) % items.Length]} #{i}", 100m + i * 25m)));
        await db.SaveChangesAsync(ct);
    }
}
