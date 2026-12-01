using Shop.Modules.Catalog.PublicApi;

namespace Shop.Modules.Cart.Tests;

/// <summary>
/// Stands in for <c>Shop.Modules.Catalog</c>: Cart is allowed to call the query interface, so the
/// tests hand it a table of products instead of starting the Catalog module next to it.
/// </summary>
internal sealed class StubCatalogQueries : ICatalogQueries
{
    private readonly Dictionary<Guid, CatalogProductSummary> _products = [];

    /// <summary>Registers a product and returns its id.</summary>
    /// <param name="sku">SKU.</param>
    /// <param name="name">Name.</param>
    /// <param name="price">Price.</param>
    /// <param name="onHand">Stock.</param>
    /// <returns>The new product id.</returns>
    internal Guid Add(string sku, string name, decimal price, int onHand = 10)
    {
        var id = Guid.CreateVersion7();

        _products[id] = new CatalogProductSummary(id, sku, name, price, "VND", onHand, 1);

        return id;
    }

    /// <summary>Changes a product's price, so a test can prove checkout re-prices from Catalog.</summary>
    /// <param name="productId">Product id.</param>
    /// <param name="price">New price.</param>
    internal void SetPrice(Guid productId, decimal price)
    {
        CatalogProductSummary current = _products[productId];

        _products[productId] = current with { Price = price, Version = current.Version + 1 };
    }

    /// <inheritdoc />
    public Task<CatalogProductSummary?> FindProductAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(_products.TryGetValue(productId, out CatalogProductSummary? product) ? product : null);
}
