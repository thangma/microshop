using Shop.Modules.Catalog.Caching;
using Shop.Modules.Catalog.Contracts;

namespace Shop.Modules.Catalog.Tests;

/// <summary>In-memory stand-in for Redis that records evictions, so the API tests assert caching behaviour.</summary>
internal sealed class RecordingProductCache : IProductCache
{
    private readonly Dictionary<Guid, ProductDto> _items = [];

    private readonly List<Guid> _evicted = [];

    internal IReadOnlyList<Guid> Evicted => _evicted;

    public Task<ProductDto?> GetAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(_items.TryGetValue(productId, out ProductDto? cached) ? cached : null);

    public Task StoreAsync(ProductDto product, CancellationToken cancellationToken)
    {
        _items[product.Id] = product;

        return Task.CompletedTask;
    }

    public Task EvictAsync(Guid productId, CancellationToken cancellationToken)
    {
        _items.Remove(productId);
        _evicted.Add(productId);

        return Task.CompletedTask;
    }
}
