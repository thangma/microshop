namespace Shop.Services.Search.Contracts;

/// <summary>One hit of <c>GET /api/v1/search/products</c> (docs/CONTRACTS.md section 2).</summary>
/// <param name="ProductId">Product id, the same one Catalog hands out.</param>
/// <param name="Sku">Stock keeping unit.</param>
/// <param name="Name">Display name.</param>
/// <param name="Price">Price in <paramref name="Currency"/>.</param>
/// <param name="Currency">Currency code.</param>
/// <param name="Score">Relevance of the hit; backends use their own scale.</param>
public sealed record ProductSearchItem(
    Guid ProductId,
    string Sku,
    string Name,
    decimal Price,
    string Currency,
    double Score);

/// <summary>The body of <c>GET /api/v1/search/products</c>.</summary>
/// <param name="Items">Hits of the requested page, best first.</param>
/// <param name="Total">Total number of matching products, not only this page.</param>
public sealed record ProductSearchResponse(IReadOnlyList<ProductSearchItem> Items, long Total);
