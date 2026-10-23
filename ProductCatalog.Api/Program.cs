using Microsoft.EntityFrameworkCore;
using ProductCatalog.Api;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("Products")
    ?? throw new InvalidOperationException("ConnectionStrings:Products must be configured.");

builder.Services.AddDbContext<ProductDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddHealthChecks().AddDbContextCheck<ProductDbContext>();
builder.Services.AddOpenApi();

var app = builder.Build();

await InitializeDatabaseAsync(app.Services);

app.MapOpenApi();
app.MapGet("/openapi", () => Results.Redirect("/openapi/v1.json"));
app.MapHealthChecks("/health");
app.MapGet("/api", () => Results.Ok(new
{
    service = "product-catalog",
    products = "/api/products",
    openapi = "/openapi/v1.json"
}));

var products = app.MapGroup("/api/products").WithTags("Products");

products.MapGet("/", async (
    ProductDbContext db,
    string? category,
    string? search,
    int page = 1,
    int pageSize = 20,
    CancellationToken cancellationToken = default) =>
{
    if (page < 1 || pageSize < 1)
    {
        return Results.Problem("Page and pageSize must be positive numbers.", statusCode: StatusCodes.Status400BadRequest);
    }

    pageSize = Math.Min(pageSize, 100);
    var query = db.Products.AsNoTracking().Where(product => product.IsActive);

    if (!string.IsNullOrWhiteSpace(category))
    {
        query = query.Where(product => product.Category.ToLower() == category.Trim().ToLower());
    }

    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim().ToLower();
        query = query.Where(product => product.Name.ToLower().Contains(term)
            || product.Description.ToLower().Contains(term)
            || product.Sku.ToLower().Contains(term));
    }

    var totalCount = await query.CountAsync(cancellationToken);
    var items = await query.OrderBy(product => product.Name)
        .Skip((page - 1) * pageSize)
        .Take(pageSize)
        .ToListAsync(cancellationToken);

    return Results.Ok(new { items, page, pageSize, totalCount });
});

products.MapGet("/{id:guid}", async (Guid id, ProductDbContext db, CancellationToken cancellationToken) =>
{
    var product = await db.Products.AsNoTracking()
        .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
    return product is null ? Results.NotFound() : Results.Ok(product);
});

products.MapPost("/", async (ProductInput input, ProductDbContext db, CancellationToken cancellationToken) =>
{
    var errors = Validate(input);
    if (errors.Count > 0)
    {
        return Results.ValidationProblem(errors);
    }

    if (await db.Products.AnyAsync(product => product.Sku == input.Sku.Trim(), cancellationToken))
    {
        return Results.Conflict(new { message = "A product with this SKU already exists." });
    }

    var now = DateTime.UtcNow;
    var product = ToProduct(input, Guid.NewGuid(), now);
    db.Products.Add(product);
    await db.SaveChangesAsync(cancellationToken);
    return Results.Created($"/api/products/{product.Id}", product);
}).AddEndpointFilter(AdminApiKeyFilter);

products.MapPut("/{id:guid}", async (
    Guid id,
    ProductInput input,
    ProductDbContext db,
    CancellationToken cancellationToken) =>
{
    var errors = Validate(input);
    if (errors.Count > 0)
    {
        return Results.ValidationProblem(errors);
    }

    var product = await db.Products.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
    if (product is null)
    {
        return Results.NotFound();
    }

    var normalizedSku = input.Sku.Trim();
    if (await db.Products.AnyAsync(item => item.Id != id && item.Sku == normalizedSku, cancellationToken))
    {
        return Results.Conflict(new { message = "A product with this SKU already exists." });
    }

    ApplyInput(product, input);
    product.UpdatedAtUtc = DateTime.UtcNow;
    await db.SaveChangesAsync(cancellationToken);
    return Results.Ok(product);
}).AddEndpointFilter(AdminApiKeyFilter);

products.MapDelete("/{id:guid}", async (Guid id, ProductDbContext db, CancellationToken cancellationToken) =>
{
    var product = await db.Products.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
    if (product is null)
    {
        return Results.NotFound();
    }

    db.Products.Remove(product);
    await db.SaveChangesAsync(cancellationToken);
    return Results.NoContent();
}).AddEndpointFilter(AdminApiKeyFilter);

app.Run();

static Dictionary<string, string[]> Validate(ProductInput input)
{
    var errors = new Dictionary<string, string[]>();

    if (string.IsNullOrWhiteSpace(input.Sku) || input.Sku.Trim().Length > 64)
        errors[nameof(input.Sku)] = ["SKU is required and must be at most 64 characters."];
    if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 160)
        errors[nameof(input.Name)] = ["Name is required and must be at most 160 characters."];
    if (string.IsNullOrWhiteSpace(input.Description) || input.Description.Trim().Length > 2000)
        errors[nameof(input.Description)] = ["Description is required and must be at most 2,000 characters."];
    if (string.IsNullOrWhiteSpace(input.Category) || input.Category.Trim().Length > 80)
        errors[nameof(input.Category)] = ["Category is required and must be at most 80 characters."];
    if (input.Price <= 0 || input.Price > 99_999_999.99m)
        errors[nameof(input.Price)] = ["Price must be greater than zero and within the supported range."];
    if (string.IsNullOrWhiteSpace(input.Currency) || input.Currency.Trim().Length != 3)
        errors[nameof(input.Currency)] = ["Currency must be a three-letter code, such as GBP."];
    if (input.ImageUrl?.Length > 2048)
        errors[nameof(input.ImageUrl)] = ["Image URL must be at most 2,048 characters."];
    if (input.StockQuantity < 0)
        errors[nameof(input.StockQuantity)] = ["Stock quantity cannot be negative."];

    return errors;
}

static async ValueTask<object?> AdminApiKeyFilter(
    EndpointFilterInvocationContext context,
    EndpointFilterDelegate next)
{
    var configuration = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
    var configuredKey = configuration["ProductApi:AdminApiKey"];
    var suppliedKey = context.HttpContext.Request.Headers["X-Admin-Api-Key"].ToString();

    if (string.IsNullOrWhiteSpace(configuredKey) || string.IsNullOrWhiteSpace(suppliedKey))
    {
        return Results.Unauthorized();
    }

    var expectedBytes = System.Text.Encoding.UTF8.GetBytes(configuredKey);
    var suppliedBytes = System.Text.Encoding.UTF8.GetBytes(suppliedKey);
    if (expectedBytes.Length != suppliedBytes.Length
        || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes))
    {
        return Results.Unauthorized();
    }

    return await next(context);
}

static Product ToProduct(ProductInput input, Guid id, DateTime now)
{
    var product = new Product
    {
        Id = id,
        Sku = string.Empty,
        Name = string.Empty,
        Description = string.Empty,
        Category = string.Empty,
        Currency = string.Empty,
        CreatedAtUtc = now,
        UpdatedAtUtc = now
    };

    ApplyInput(product, input);
    return product;
}

static void ApplyInput(Product product, ProductInput input)
{
    product.Sku = input.Sku.Trim();
    product.Name = input.Name.Trim();
    product.Description = input.Description.Trim();
    product.Category = input.Category.Trim();
    product.Price = decimal.Round(input.Price, 2);
    product.Currency = input.Currency.Trim().ToUpperInvariant();
    product.ImageUrl = string.IsNullOrWhiteSpace(input.ImageUrl) ? null : input.ImageUrl.Trim();
    product.StockQuantity = input.StockQuantity;
    product.IsActive = input.IsActive;
}

static async Task InitializeDatabaseAsync(IServiceProvider services)
{
    await using var scope = services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ProductDbContext>();
    await db.Database.OpenConnectionAsync();

    var connection = db.Database.GetDbConnection();
    await using var lockCommand = connection.CreateCommand();
    lockCommand.CommandText = "SELECT pg_advisory_lock(726184205);";
    await lockCommand.ExecuteScalarAsync();

    try
    {
        await db.Database.EnsureCreatedAsync();

        if (await db.Products.AnyAsync())
        {
            return;
        }

        var now = DateTime.UtcNow;
        db.Products.AddRange(
            new Product
            {
                Id = Guid.NewGuid(), Sku = "SW-SHOE-001", Name = "Premium Sneakers",
                Description = "Comfortable everyday sneakers with a modern design.", Category = "Shoes",
                Price = 59.99m, Currency = "GBP", StockQuantity = 24,
                ImageUrl = "https://images.unsplash.com/photo-1542291026-7eec264c27ff?auto=format&fit=crop&w=700&q=80",
                CreatedAtUtc = now, UpdatedAtUtc = now
            },
            new Product
            {
                Id = Guid.NewGuid(), Sku = "SW-WATCH-001", Name = "Smart Watch",
                Description = "Stay connected and track your day in style.", Category = "Electronics",
                Price = 89.99m, Currency = "GBP", StockQuantity = 15,
                ImageUrl = "https://images.unsplash.com/photo-1523275335684-37898b6baf30?auto=format&fit=crop&w=700&q=80",
                CreatedAtUtc = now, UpdatedAtUtc = now
            },
            new Product
            {
                Id = Guid.NewGuid(), Sku = "SW-HOME-001", Name = "Modern Home Decor",
                Description = "Stylish pieces designed to make your space feel special.", Category = "Home & Living",
                Price = 34.99m, Currency = "GBP", StockQuantity = 32,
                ImageUrl = "https://images.unsplash.com/photo-1494438639946-1ebd1d20bf85?auto=format&fit=crop&w=700&q=80",
                CreatedAtUtc = now, UpdatedAtUtc = now
            });

        await db.SaveChangesAsync();
    }
    finally
    {
        lockCommand.CommandText = "SELECT pg_advisory_unlock(726184205);";
        await lockCommand.ExecuteScalarAsync();
        await db.Database.CloseConnectionAsync();
    }
}