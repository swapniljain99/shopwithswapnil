namespace ProductCatalog.Api;

public sealed class Product
{
    public Guid Id { get; set; }
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public required string Category { get; set; }
    public decimal Price { get; set; }
    public required string Currency { get; set; }
    public string? ImageUrl { get; set; }
    public int StockQuantity { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed record ProductInput(
    string Sku,
    string Name,
    string Description,
    string Category,
    decimal Price,
    string Currency,
    string? ImageUrl,
    int StockQuantity,
    bool IsActive = true);