namespace Shop.Services.Search.Indexing;

/// <summary>
/// The index behind the query endpoint. Two implementations: OpenSearch, and PostgreSQL full-text
/// search for the mode without a search container (docs/INFRA.md section 8).
/// </summary>
public interface IProductIndex
{
    /// <summary>Creates the index (or its table) when it is missing. Idempotent, run at start-up.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the index can be written.</returns>
    Task EnsureIndexAsync(CancellationToken cancellationToken);

    /// <summary>Stores the document, ignoring it when the index already holds a newer version.</summary>
    /// <param name="document">The product.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the document is indexed.</returns>
    Task UpsertAsync(ProductDocument document, CancellationToken cancellationToken);

    /// <summary>Removes the document, ignoring the call when the index holds a newer version.</summary>
    /// <param name="productId">Product id.</param>
    /// <param name="version">Version the deletion represents.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the document is gone.</returns>
    Task DeleteAsync(Guid productId, int version, CancellationToken cancellationToken);

    /// <summary>Runs a query.</summary>
    /// <param name="query">Text, category and paging.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The requested page and the total number of matches.</returns>
    Task<ProductPage> SearchAsync(ProductSearchQuery query, CancellationToken cancellationToken);
}
