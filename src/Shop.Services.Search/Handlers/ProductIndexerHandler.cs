using Shop.Messages.Catalog;
using Shop.Services.Search.Indexing;

namespace Shop.Services.Search.Handlers;

/// <summary>
/// Fills the index from the catalog events. Both handlers are idempotent twice over: the index
/// refuses an older version, and Wolverine's inbox refuses a repeated envelope
/// (docs/CONVENTIONS.md section 5). Static class, like every other handler in this repository.
/// </summary>
public static class ProductIndexerHandler
{
    /// <summary>Indexes a created or changed product.</summary>
    /// <param name="message">The event.</param>
    /// <param name="index">The index to write.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the document is stored.</returns>
    public static Task Handle(
        ProductUpserted message,
        IProductIndex index,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(index);

        // No log line of its own: a static handler cannot be an `ILogger<T>` category, and the index
        // reports what it ignored. A write that throws is the message that matters, and Wolverine
        // retries it into the dead-letter queue.
        return index.UpsertAsync(ProductDocument.From(message), cancellationToken);
    }

    /// <summary>Removes a deleted product.</summary>
    /// <param name="message">The event.</param>
    /// <param name="index">The index to write.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the document is gone.</returns>
    public static Task Handle(
        ProductDeleted message,
        IProductIndex index,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(index);

        return index.DeleteAsync(message.ProductId, message.Version, cancellationToken);
    }
}
