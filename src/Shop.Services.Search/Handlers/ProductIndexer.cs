using Shop.Messages.Catalog;
using Shop.Services.Search.Indexing;

namespace Shop.Services.Search.Handlers;

/// <summary>
/// Fills the index from the catalog events. Both handlers are idempotent twice over: the index
/// refuses an older version, and Wolverine's inbox refuses a repeated envelope
/// (docs/CONVENTIONS.md section 5). Static class, like every other handler in this repository.
/// </summary>
public static partial class ProductIndexer
{
    /// <summary>Indexes a created or changed product.</summary>
    /// <param name="message">The event.</param>
    /// <param name="index">The index to write.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the document is stored.</returns>
    public static async Task Handle(
        ProductUpserted message,
        IProductIndex index,
        ILogger<ProductIndexer> logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(logger);

        await index.UpsertAsync(ProductDocument.From(message), cancellationToken).ConfigureAwait(false);

        LogIndexed(logger, message.ProductId, message.Version);
    }

    /// <summary>Removes a deleted product.</summary>
    /// <param name="message">The event.</param>
    /// <param name="index">The index to write.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the document is gone.</returns>
    public static async Task Handle(
        ProductDeleted message,
        IProductIndex index,
        ILogger<ProductIndexer> logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(logger);

        await index.DeleteAsync(message.ProductId, message.Version, cancellationToken).ConfigureAwait(false);

        LogRemoved(logger, message.ProductId, message.Version);
    }

    // Source-generated: the version is an `int`, and handing it to the logger the usual way boxes it
    // on every message, even when Information is off (CA1873).
    [LoggerMessage(Level = LogLevel.Information, Message = "Indexed product {ProductId} at version {Version}")]
    private static partial void LogIndexed(ILogger logger, Guid productId, int version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed product {ProductId} from the index at version {Version}")]
    private static partial void LogRemoved(ILogger logger, Guid productId, int version);
}
