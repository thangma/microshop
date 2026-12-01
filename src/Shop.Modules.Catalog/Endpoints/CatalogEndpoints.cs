using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Shop.BuildingBlocks.Auth;
using Shop.Modules.Catalog.Caching;
using Shop.Modules.Catalog.Contracts;
using Shop.Modules.Catalog.Data;

namespace Shop.Modules.Catalog.Endpoints;

/// <summary>
/// The Catalog HTTP surface (docs/CONTRACTS.md section 2): public reads, admin-only writes, RFC 9457
/// problem details on every failure, and a Redis read cache the writes evict.
/// </summary>
internal static class CatalogEndpoints
{
    private const string _basePath = "/api/v1/catalog/products";

    private const int _defaultPageSize = 20;

    private const int _maxPageSize = 100;

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RouteGroupBuilder group = endpoints.MapGroup(_basePath);

        group.MapGet("", ListAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPost("", CreateAsync).RequireAuthorization(ShopRoles.AdminPolicy);
        group.MapPut("/{id:guid}", UpdateAsync).RequireAuthorization(ShopRoles.AdminPolicy);
        group.MapDelete("/{id:guid}", DeleteAsync).RequireAuthorization(ShopRoles.AdminPolicy);
        group.MapPut("/{id:guid}/stock", UpdateStockAsync).RequireAuthorization(ShopRoles.AdminPolicy);
    }

    private static async Task<IResult> ListAsync(
        CatalogDbContext db,
        string? category,
        int? page,
        int? pageSize,
        CancellationToken cancellationToken)
    {
        int currentPage = page ?? 1;
        int size = pageSize ?? _defaultPageSize;

        if (currentPage < 1 || size is < 1 or > _maxPageSize)
        {
            return Problem(400, "invalid-paging", $"page must be 1 or more and pageSize between 1 and {_maxPageSize}.");
        }

        IQueryable<Product> query = db.Products.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(category))
        {
            query = query.Where(product => product.Category == category);
        }

        int total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        List<Product> products = await query
            .Include(product => product.Stock)
            .OrderBy(product => product.Name)
            .ThenBy(product => product.Id)
            .Skip((currentPage - 1) * size)
            .Take(size)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var items = products.Select(ToDto).ToList();

        return Results.Ok(new ProductPage(items, total, currentPage, size));
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        CatalogDbContext db,
        IProductCache cache,
        CancellationToken cancellationToken)
    {
        ProductDto? cached = await cache.GetAsync(id, cancellationToken).ConfigureAwait(false);

        if (cached is not null)
        {
            return Results.Ok(cached);
        }

        Product? product = await db.Products
            .AsNoTracking()
            .Include(entity => entity.Stock)
            .FirstOrDefaultAsync(entity => entity.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (product is null)
        {
            return NotFound(id);
        }

        ProductDto dto = ToDto(product);
        await cache.StoreAsync(dto, cancellationToken).ConfigureAwait(false);

        return Results.Ok(dto);
    }

    private static async Task<IResult> CreateAsync(
        CreateProductRequest request,
        CatalogDbContext db,
        IProductCache cache,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string[]>? errors = Validate(request);

        if (errors is not null)
        {
            return Problem(400, "invalid-request", "The request body is invalid.", errors);
        }

        string sku = request.Sku!.Trim();
        bool skuTaken = await db.Products
            .AsNoTracking()
            .AnyAsync(product => product.Sku == sku, cancellationToken)
            .ConfigureAwait(false);

        if (skuTaken)
        {
            return Problem(409, "duplicate-sku", $"A product with sku '{sku}' already exists.");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var id = Guid.CreateVersion7();

        Product product = new()
        {
            Id = id,
            Sku = sku,
            Name = request.Name!.Trim(),
            Description = request.Description?.Trim() ?? string.Empty,
            Category = request.Category!.Trim(),
            Price = request.Price!.Value,
            Currency = NormalizeCurrency(request.Currency),
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
            Stock = new Stock { ProductId = id, OnHand = request.OnHand ?? 0 },
        };

        db.Products.Add(product);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        ProductDto dto = ToDto(product);
        await cache.StoreAsync(dto, cancellationToken).ConfigureAwait(false);

        return Results.Created($"{_basePath}/{id}", dto);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateProductRequest request,
        CatalogDbContext db,
        IProductCache cache,
        CancellationToken cancellationToken)
    {
        Product? product = await db.Products
            .Include(entity => entity.Stock)
            .FirstOrDefaultAsync(entity => entity.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (product is null)
        {
            return NotFound(id);
        }

        Dictionary<string, string[]>? errors = Validate(request);

        if (errors is not null)
        {
            return Problem(400, "invalid-request", "The request body is invalid.", errors);
        }

        product.Name = request.Name!.Trim();
        product.Description = request.Description?.Trim() ?? string.Empty;
        product.Category = request.Category!.Trim();
        product.Price = request.Price!.Value;
        product.Currency = NormalizeCurrency(request.Currency ?? product.Currency);
        product.Version++;
        product.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await cache.EvictAsync(id, cancellationToken).ConfigureAwait(false);

        return Results.Ok(ToDto(product));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id,
        CatalogDbContext db,
        IProductCache cache,
        CancellationToken cancellationToken)
    {
        Product? product = await db.Products
            .FirstOrDefaultAsync(entity => entity.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (product is null)
        {
            return NotFound(id);
        }

        db.Products.Remove(product);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await cache.EvictAsync(id, cancellationToken).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static async Task<IResult> UpdateStockAsync(
        Guid id,
        UpdateStockRequest request,
        CatalogDbContext db,
        IProductCache cache,
        CancellationToken cancellationToken)
    {
        if (request.OnHand is null or < 0)
        {
            Dictionary<string, string[]> errors = new() { ["onHand"] = ["onHand must be zero or more"] };

            return Problem(400, "invalid-request", "The request body is invalid.", errors);
        }

        Product? product = await db.Products
            .Include(entity => entity.Stock)
            .FirstOrDefaultAsync(entity => entity.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (product is null)
        {
            return NotFound(id);
        }

        product.Stock ??= new Stock { ProductId = product.Id };
        product.Stock.OnHand = request.OnHand.Value;
        product.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await cache.EvictAsync(id, cancellationToken).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static IResult NotFound(Guid id) =>
        Problem(404, "product-not-found", $"No product with id '{id}'.");

    private static IResult Problem(
        int statusCode,
        string type,
        string title,
        Dictionary<string, string[]>? errors = null)
    {
        Dictionary<string, object?> extensions = [];

        if (errors is not null)
        {
            extensions["errors"] = errors;
        }

        return Results.Problem(
            title: title,
            statusCode: statusCode,
            type: $"https://shop.local/problems/{type}",
            extensions: extensions);
    }

    private static Dictionary<string, string[]>? Validate(CreateProductRequest request)
    {
        Dictionary<string, string[]> errors = [];

        RequireTextField(errors, "sku", request.Sku);
        RequireTextField(errors, "name", request.Name);
        RequireTextField(errors, "category", request.Category);

        if (request.Price is null or <= 0)
        {
            errors["price"] = ["price must be greater than zero"];
        }

        if (request.OnHand is < 0)
        {
            errors["onHand"] = ["onHand must be zero or more"];
        }

        return errors.Count == 0 ? null : errors;
    }

    private static Dictionary<string, string[]>? Validate(UpdateProductRequest request)
    {
        Dictionary<string, string[]> errors = [];

        RequireTextField(errors, "name", request.Name);
        RequireTextField(errors, "category", request.Category);

        if (request.Price is null or <= 0)
        {
            errors["price"] = ["price must be greater than zero"];
        }

        return errors.Count == 0 ? null : errors;
    }

    private static void RequireTextField(Dictionary<string, string[]> errors, string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors[field] = [$"{field} is required"];
        }
    }

    private static string NormalizeCurrency(string? currency) =>
        string.IsNullOrWhiteSpace(currency) ? "VND" : currency.Trim().ToUpperInvariant();

    private static ProductDto ToDto(Product product) => new(
        product.Id,
        product.Sku,
        product.Name,
        product.Description,
        product.Category,
        product.Price,
        product.Currency,
        product.Version,
        product.Stock?.OnHand ?? 0,
        product.CreatedAt,
        product.UpdatedAt);
}
