using Shop.Services.Search.Contracts;
using Shop.Services.Search.Indexing;

namespace Shop.Services.Search.Endpoints;

/// <summary>The public query endpoint of <c>docs/CONTRACTS.md</c> section 2.</summary>
internal static class SearchEndpoints
{
    /// <summary>Largest page a caller may ask for; a bigger one is clamped, not refused.</summary>
    private const int _maxPageSize = 100;

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/v1/search").WithTags("Search");

        group.MapGet("/products", SearchAsync);
    }

    private static async Task<IResult> SearchAsync(
        IProductIndex index,
        string? q,
        string? category,
        int? page,
        int? pageSize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(index);

        var query = new ProductSearchQuery(
            q?.Trim() ?? string.Empty,
            category?.Trim() ?? string.Empty,
            Math.Max(page ?? 1, 1),
            Math.Clamp(pageSize ?? 20, 1, _maxPageSize));

        ProductPage result = await index.SearchAsync(query, cancellationToken).ConfigureAwait(false);

        return Results.Ok(new ProductSearchResponse(
            [.. result.Hits.Select(hit => new ProductSearchItem(
                hit.ProductId,
                hit.Sku,
                hit.Name,
                hit.Price,
                hit.Currency,
                hit.Score))],
            result.Total));
    }
}
