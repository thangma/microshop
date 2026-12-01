namespace Shop.Modules.Catalog.Contracts;

/// <summary>A product as the API returns it. <c>onHand</c> comes from <c>catalog.stock</c>.</summary>
/// <param name="Id">Product id.</param>
/// <param name="Sku">Stock keeping unit, unique.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Long description.</param>
/// <param name="Category">One of the seeded categories.</param>
/// <param name="Price">Price in <paramref name="Currency"/>.</param>
/// <param name="Currency">ISO-like currency code, <c>VND</c> by default.</param>
/// <param name="Version">Incremented on every change.</param>
/// <param name="OnHand">Units available.</param>
/// <param name="CreatedAt">Creation timestamp, UTC.</param>
/// <param name="UpdatedAt">Last change timestamp, UTC.</param>
public sealed record ProductDto(
    Guid Id,
    string Sku,
    string Name,
    string Description,
    string Category,
    decimal Price,
    string Currency,
    int Version,
    int OnHand,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
