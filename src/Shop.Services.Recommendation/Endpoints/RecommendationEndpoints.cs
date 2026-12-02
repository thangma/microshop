using Shop.Services.Recommendation.Contracts;
using Shop.Services.Recommendation.Data;

namespace Shop.Services.Recommendation.Endpoints;

/// <summary>The public similarity endpoint of <c>docs/CONTRACTS.md</c> section 2.</summary>
internal static class RecommendationEndpoints
{
    /// <summary>Largest answer a caller may ask for; a bigger one is clamped, not refused.</summary>
    private const int _maxLimit = 20;

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/v1/recommendations").WithTags("Recommendations");

        group.MapGet("/products/{productId:guid}", SimilarAsync);
    }

    private static async Task<IResult> SimilarAsync(
        Guid productId,
        RecommendationStore store,
        int? limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);

        if (!await store.ContainsAsync(productId, cancellationToken).ConfigureAwait(false))
        {
            // The id is unknown to this service: it was never indexed, or it was deleted. An empty list
            // would look like "no neighbours", which is a different answer.
            return Problem(
                StatusCodes.Status404NotFound,
                "product-not-indexed",
                "The product is not in the recommendation index.");
        }

        IReadOnlyList<Neighbour> neighbours = await store
            .SimilarAsync(productId, Math.Clamp(limit ?? 5, 1, _maxLimit), cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(new RecommendationResponse(
            [.. neighbours.Select(neighbour => new RecommendationItem(
                neighbour.ProductId,
                neighbour.Sku,
                neighbour.Name,
                neighbour.Category,
                neighbour.Price,
                neighbour.Currency,
                neighbour.Similarity,
                neighbour.Units))]));
    }

    private static IResult Problem(int statusCode, string type, string title) =>
        Results.Problem(
            title: title,
            statusCode: statusCode,
            type: $"https://shop.local/problems/{type}");
}
