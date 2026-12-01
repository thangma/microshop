using Shop.Modules.Catalog.Contracts;

namespace Shop.Modules.Catalog.Data;

/// <summary>Entity to contract mapping, so the endpoints and the handlers describe a product the same way.</summary>
internal static class ProductMapping
{
    internal static ProductDto ToDto(Product product)
    {
        ArgumentNullException.ThrowIfNull(product);

        return new ProductDto(
            product.Id,
            product.Sku,
            product.Name,
            product.Description,
            product.Category,
            product.Price,
            product.Currency,
            product.Version,
            product.Stock?.OnHand ?? 0,
            product.CreatedAt,
            product.UpdatedAt);
    }
}
