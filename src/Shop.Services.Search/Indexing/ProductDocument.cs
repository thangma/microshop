using Shop.Messages.Catalog;

namespace Shop.Services.Search.Indexing;

/// <summary>
/// One product as the index stores it. <see cref="Version"/> is what makes the consumer idempotent:
/// an event older than the stored document is ignored (docs/CONTRACTS.md section 1).
/// </summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Sku">Stock keeping unit.</param>
/// <param name="Name">Display name, the main searchable field.</param>
/// <param name="Description">Long description, searchable with a lower weight.</param>
/// <param name="Category">Category, a filter.</param>
/// <param name="Price">Price in <paramref name="Currency"/>.</param>
/// <param name="Currency">Currency code.</param>
/// <param name="Version">Version of the product this document was built from.</param>
public sealed record ProductDocument(
    Guid ProductId,
    string Sku,
    string Name,
    string Description,
    string Category,
    decimal Price,
    string Currency,
    int Version)
{
    /// <summary>Builds the document from the catalog event.</summary>
    /// <param name="message">The event.</param>
    /// <returns>The document to store.</returns>
    public static ProductDocument From(ProductUpserted message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return new ProductDocument(
            message.ProductId,
            message.Sku,
            message.Name,
            message.Description,
            message.Category,
            message.Price,
            message.Currency,
            message.Version);
    }
}

/// <summary>A query as the endpoints parse it, before any backend sees it.</summary>
/// <param name="Text">Free text; empty means "no text filter".</param>
/// <param name="Category">Category filter; empty means "every category".</param>
/// <param name="Page">One-based page number.</param>
/// <param name="PageSize">Hits per page.</param>
public sealed record ProductSearchQuery(string Text, string Category, int Page, int PageSize)
{
    /// <summary>Hits to skip.</summary>
    public int Offset => (Page - 1) * PageSize;
}

/// <summary>One hit as a backend produces it, before it becomes the response contract.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Sku">Stock keeping unit.</param>
/// <param name="Name">Display name.</param>
/// <param name="Price">Price.</param>
/// <param name="Currency">Currency code.</param>
/// <param name="Score">Relevance.</param>
public sealed record ProductHit(
    Guid ProductId,
    string Sku,
    string Name,
    decimal Price,
    string Currency,
    double Score);

/// <summary>What a backend answers: the page and the total.</summary>
/// <param name="Hits">Hits of the page.</param>
/// <param name="Total">Total number of matches.</param>
public sealed record ProductPage(IReadOnlyList<ProductHit> Hits, long Total);
