using Shop.Messages.Ordering;
using Shop.Services.Recommendation.Data;

namespace Shop.Services.Recommendation.Handlers;

/// <summary>
/// Counts what confirmed orders bought. The counters do not carry the recommendation on their own -
/// they break ties between equally similar neighbours, so a product people actually buy wins over one
/// nobody wants (see the ordering of <see cref="RecommendationStore.SimilarAsync"/>).
/// </summary>
public static class PurchaseSignalHandler
{
    /// <summary>Adds the units of one confirmed order.</summary>
    /// <param name="message">The event.</param>
    /// <param name="store">The vector store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when every line is counted.</returns>
    public static async Task Handle(
        OrderConfirmed message,
        RecommendationStore store,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(store);

        foreach (OrderedLine line in message.Lines)
        {
            await store
                .RecordPurchaseAsync(line.ProductId, line.Quantity, cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
