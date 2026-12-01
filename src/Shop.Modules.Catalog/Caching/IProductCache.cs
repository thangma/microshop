using Shop.Modules.Catalog.Contracts;

namespace Shop.Modules.Catalog.Caching;

/// <summary>
/// Read cache for product-by-id (docs/ARCHITECTURE.md section 4: 5 minute TTL, evicted on update).
/// An interface so the API tests can assert the eviction without a Redis container.
/// </summary>
public interface IProductCache
{
    /// <summary>Returns the cached product, or <c>null</c> on a miss.</summary>
    /// <param name="productId">Product id.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<ProductDto?> GetAsync(Guid productId, CancellationToken cancellationToken);

    /// <summary>Caches a product for the configured TTL.</summary>
    /// <param name="product">The product to cache.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task StoreAsync(ProductDto product, CancellationToken cancellationToken);

    /// <summary>Drops the cached product. Called whenever the product changes.</summary>
    /// <param name="productId">Product id.</param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    Task EvictAsync(Guid productId, CancellationToken cancellationToken);
}
