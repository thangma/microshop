namespace Shop.Modules.Catalog.Contracts;

/// <summary>Body of <c>POST /api/v1/catalog/products</c>.</summary>
/// <param name="Sku">Unique stock keeping unit, required.</param>
/// <param name="Name">Display name, required.</param>
/// <param name="Description">Long description, optional.</param>
/// <param name="Category">Category, required.</param>
/// <param name="Price">Price in <paramref name="Currency"/>, greater than zero.</param>
/// <param name="Currency">Defaults to <c>VND</c>.</param>
/// <param name="OnHand">Initial stock, defaults to 0.</param>
public sealed record CreateProductRequest(
    string? Sku,
    string? Name,
    string? Description,
    string? Category,
    decimal? Price,
    string? Currency,
    int? OnHand);

/// <summary>Body of <c>PUT /api/v1/catalog/products/{id}</c>. The SKU is immutable.</summary>
/// <param name="Name">Display name, required.</param>
/// <param name="Description">Long description, optional.</param>
/// <param name="Category">Category, required.</param>
/// <param name="Price">Price, greater than zero.</param>
/// <param name="Currency">Defaults to the current currency.</param>
public sealed record UpdateProductRequest(
    string? Name,
    string? Description,
    string? Category,
    decimal? Price,
    string? Currency);

/// <summary>Body of <c>PUT /api/v1/catalog/products/{id}/stock</c>.</summary>
/// <param name="OnHand">Units available, zero or more.</param>
public sealed record UpdateStockRequest(int? OnHand);
