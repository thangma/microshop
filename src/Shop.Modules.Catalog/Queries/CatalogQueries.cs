using Microsoft.EntityFrameworkCore;
using Shop.Modules.Catalog.Data;
using Shop.Modules.Catalog.PublicApi;

namespace Shop.Modules.Catalog.Queries;

/// <summary>
/// <see cref="ICatalogQueries"/> over the Catalog database. Read-only and uncached on purpose: Cart
/// needs the price at the moment it asks, not the price a cache remembered (CONVENTIONS section 6).
/// </summary>
public sealed class CatalogQueries(CatalogDbContext db) : ICatalogQueries
{
    /// <inheritdoc />
    public async Task<CatalogProductSummary?> FindProductAsync(Guid productId, CancellationToken cancellationToken)
    {
        Product? product = await db.Products
            .AsNoTracking()
            .Include(entity => entity.Stock)
            .FirstOrDefaultAsync(entity => entity.Id == productId, cancellationToken)
            .ConfigureAwait(false);

        if (product is null)
        {
            return null;
        }

        return new CatalogProductSummary(
            product.Id,
            product.Sku,
            product.Name,
            product.Price,
            product.Currency,
            product.Stock?.OnHand ?? 0,
            product.Version);
    }
}
