namespace Shop.Messages.Catalog;

/// <summary>Every line of an order is reserved. Ordering may now charge the customer.</summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
public sealed record StockReserved(Guid OrderId);

/// <summary>At least one line could not be reserved, so nothing was. Ordering cancels the order.</summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
/// <param name="Reason">Why the reservation failed, for the order's <c>cancelReason</c>.</param>
/// <param name="ProductIds">The products that made it impossible.</param>
public sealed record StockReservationFailed(Guid OrderId, string Reason, IReadOnlyList<Guid> ProductIds);

/// <summary>The reservation is gone: the stock it held is available again.</summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
public sealed record StockReleased(Guid OrderId);

/// <summary>Reserve stock for an order. All-or-nothing and idempotent per <paramref name="OrderId"/>.</summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
/// <param name="Lines">What to reserve.</param>
public sealed record ReserveStock(Guid OrderId, IReadOnlyList<StockLine> Lines);

/// <summary>One requested line of a <see cref="ReserveStock"/>.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Quantity">Units to reserve.</param>
public sealed record StockLine(Guid ProductId, int Quantity);

/// <summary>Release whatever an order still holds. Idempotent per <paramref name="OrderId"/>.</summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
public sealed record ReleaseStock(Guid OrderId);
