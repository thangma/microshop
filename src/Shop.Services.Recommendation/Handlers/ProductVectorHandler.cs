using Shop.Messages.Catalog;
using Shop.Services.Recommendation.Data;
using Shop.Services.Recommendation.Embeddings;

namespace Shop.Services.Recommendation.Handlers;

/// <summary>
/// Keeps one vector per product, built from the same text Search indexes: name, description and
/// category. Idempotent twice over - the store ignores an older version, and Wolverine's inbox
/// ignores a repeated envelope (docs/CONVENTIONS.md section 5).
/// </summary>
public static class ProductVectorHandler
{
    /// <summary>Embeds a created or changed product.</summary>
    /// <param name="message">The event.</param>
    /// <param name="embeddings">The configured provider.</param>
    /// <param name="store">The vector store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the vector is stored.</returns>
    public static async Task Handle(
        ProductUpserted message,
        IEmbeddingProvider embeddings,
        RecommendationStore store,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(embeddings);
        ArgumentNullException.ThrowIfNull(store);

        string text = $"{message.Name} {message.Description} {message.Category}";

        IReadOnlyList<float> vector = await embeddings.EmbedAsync(text, cancellationToken).ConfigureAwait(false);

        await store
            .UpsertAsync(
                message.ProductId,
                message.Sku,
                message.Name,
                message.Category,
                message.Price,
                message.Currency,
                message.Version,
                vector,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Forgets a deleted product.</summary>
    /// <param name="message">The event.</param>
    /// <param name="store">The vector store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the rows are gone.</returns>
    public static Task Handle(
        ProductDeleted message,
        RecommendationStore store,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(store);

        return store.DeleteAsync(message.ProductId, cancellationToken);
    }
}
