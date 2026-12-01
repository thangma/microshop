namespace Shop.Modules.Catalog.PublicApi;

/// <summary>
/// The synchronous query surface Catalog offers other modules (CONVENTIONS section 3): Cart reads
/// prices here, it never touches <c>catalog.*</c> itself. Queries only - nothing writes through it.
/// </summary>
public interface ICatalogQueries
{
    /// <summary>Finds a product by id.</summary>
    /// <param name="productId">Product id.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The product, or <c>null</c> when it does not exist.</returns>
    Task<CatalogProductSummary?> FindProductAsync(Guid productId, CancellationToken cancellationToken);
}

/// <summary>What another module may know about a product.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Sku">Stock keeping unit.</param>
/// <param name="Name">Display name.</param>
/// <param name="Price">Current price in <paramref name="Currency"/>.</param>
/// <param name="Currency">Currency code.</param>
/// <param name="OnHand">Units available, for the checkout stock check.</param>
/// <param name="Version">Product version, so a caller can tell a change happened.</param>
public sealed record CatalogProductSummary(
    Guid ProductId,
    string Sku,
    string Name,
    decimal Price,
    string Currency,
    int OnHand,
    int Version);
