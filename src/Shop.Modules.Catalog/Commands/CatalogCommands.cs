using Shop.Modules.Catalog.Contracts;

namespace Shop.Modules.Catalog.Commands;

/// <summary>Creates a product and publishes <c>ProductUpserted</c>. Returns <c>null</c> on a duplicate SKU.</summary>
/// <param name="Sku">Unique stock keeping unit, already validated.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Long description.</param>
/// <param name="Category">Category.</param>
/// <param name="Price">Price, greater than zero.</param>
/// <param name="Currency">Currency code.</param>
/// <param name="OnHand">Initial stock.</param>
public sealed record CreateProductCommand(
    string Sku,
    string Name,
    string Description,
    string Category,
    decimal Price,
    string Currency,
    int OnHand);

/// <summary>Changes a product, bumps its version and publishes <c>ProductUpserted</c>.</summary>
/// <param name="Id">Product id.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Long description.</param>
/// <param name="Category">Category.</param>
/// <param name="Price">Price, greater than zero.</param>
/// <param name="Currency">Currency code.</param>
public sealed record UpdateProductCommand(
    Guid Id,
    string Name,
    string Description,
    string Category,
    decimal Price,
    string Currency);

/// <summary>Deletes a product and publishes <c>ProductDeleted</c>.</summary>
/// <param name="Id">Product id.</param>
public sealed record DeleteProductCommand(Guid Id);

/// <summary>Sets the stock on hand. Stock is not part of <c>ProductUpserted</c>, so nothing is published.</summary>
/// <param name="Id">Product id.</param>
/// <param name="OnHand">Units available, zero or more.</param>
public sealed record UpdateStockCommand(Guid Id, int OnHand);

/// <summary>
/// What a write handler returns: the product as it now stands, or <c>null</c> when the product is
/// gone. Deliberately not a message type - the endpoint, not the bus, decides the HTTP status.
/// </summary>
/// <param name="Product">The product after the change, or <c>null</c>.</param>
public sealed record ProductWriteResult(ProductDto? Product);
