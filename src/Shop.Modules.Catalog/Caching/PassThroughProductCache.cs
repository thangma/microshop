using Shop.Modules.Catalog.Contracts;

namespace Shop.Modules.Catalog.Caching;

/// <summary>Used when no Redis connection string is configured: every read goes to PostgreSQL.</summary>
internal sealed class PassThroughProductCache : IProductCache
{
    /// <inheritdoc />
    public Task<ProductDto?> GetAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult<ProductDto?>(null);

    /// <inheritdoc />
    public Task StoreAsync(ProductDto product, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task EvictAsync(Guid productId, CancellationToken cancellationToken) => Task.CompletedTask;
}
