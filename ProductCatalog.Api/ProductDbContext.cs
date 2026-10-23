using Microsoft.EntityFrameworkCore;

namespace ProductCatalog.Api;

public sealed class ProductDbContext(DbContextOptions<ProductDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var product = modelBuilder.Entity<Product>();
        product.HasKey(item => item.Id);
        product.HasIndex(item => item.Sku).IsUnique();
        product.Property(item => item.Sku).HasMaxLength(64).IsRequired();
        product.Property(item => item.Name).HasMaxLength(160).IsRequired();
        product.Property(item => item.Description).HasMaxLength(2000).IsRequired();
        product.Property(item => item.Category).HasMaxLength(80).IsRequired();
        product.Property(item => item.Price).HasPrecision(10, 2);
        product.Property(item => item.Currency).HasMaxLength(3).IsRequired();
        product.Property(item => item.ImageUrl).HasMaxLength(2048);
    }
}