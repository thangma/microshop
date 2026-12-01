namespace Shop.Messages.Catalog;

/// <summary>
/// A product was created or changed. Published by Catalog to <c>shop.events</c>; Search and
/// Recommendation consume it (docs/CONTRACTS.md section 1). <c>Version</c> grows on every change.
/// </summary>
/// <param name="ProductId">Product id, the natural key for consumers.</param>
/// <param name="Sku">Stock keeping unit.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Long description.</param>
/// <param name="Category">Category.</param>
/// <param name="Price">Price in <paramref name="Currency"/>.</param>
/// <param name="Currency">ISO-like currency code.</param>
/// <param name="Version">Version of the product after this change.</param>
public sealed record ProductUpserted(
    Guid ProductId,
    string Sku,
    string Name,
    string Description,
    string Category,
    decimal Price,
    string Currency,
    int Version);

/// <summary>A product was deleted. Consumers must remove it from their indexes.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Version">Version the deletion represents: the last version plus one.</param>
public sealed record ProductDeleted(Guid ProductId, int Version);
