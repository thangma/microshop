namespace Shop.Messages.Ordering;

/// <summary>
/// The order reached a final, successful state. Cart clears itself, Catalog commits the stock
/// reservation, Recommendation learns from the purchase (docs/CONTRACTS.md section 1).
/// </summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
/// <param name="CustomerId">The customer who bought.</param>
/// <param name="Lines">What was bought, so a consumer needs no second query.</param>
public sealed record OrderConfirmed(Guid OrderId, string CustomerId, IReadOnlyList<OrderedLine> Lines);

/// <summary>The order will not happen. Cart reopens itself so the customer can try again.</summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
/// <param name="CustomerId">The customer whose order was cancelled.</param>
/// <param name="Reason">One of <c>OutOfStock</c>, <c>PaymentFailed</c>, <c>PaymentTimeout</c>, <c>SagaTimeout</c>.</param>
public sealed record OrderCancelled(Guid OrderId, string CustomerId, string Reason);

/// <summary>One line of an order, as the order stored it.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Quantity">Units bought.</param>
public sealed record OrderedLine(Guid ProductId, int Quantity);
