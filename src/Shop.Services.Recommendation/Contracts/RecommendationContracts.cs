namespace Shop.Services.Recommendation.Contracts;

/// <summary>
/// One neighbour of <c>GET /api/v1/recommendations/products/{id}</c>. The fields are the ones a
/// product card needs, because the BFF builds the card straight from this answer - the same shape
/// Search returns, plus the units the ranking counted.
/// </summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Sku">Stock keeping unit.</param>
/// <param name="Name">Display name.</param>
/// <param name="Category">Category.</param>
/// <param name="Price">Price in <paramref name="Currency"/>.</param>
/// <param name="Currency">ISO-like currency code.</param>
/// <param name="Score">Cosine similarity in <c>[0,1]</c>, 1 meaning the same direction.</param>
/// <param name="Units">Units of it that confirmed orders bought.</param>
public sealed record RecommendationItem(
    Guid ProductId,
    string Sku,
    string Name,
    string Category,
    decimal Price,
    string Currency,
    double Score,
    int Units);

/// <summary>The body of <c>GET /api/v1/recommendations/products/{id}</c>.</summary>
/// <param name="Items">Neighbours, nearest first.</param>
public sealed record RecommendationResponse(IReadOnlyList<RecommendationItem> Items);
