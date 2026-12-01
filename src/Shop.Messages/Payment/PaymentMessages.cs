namespace Shop.Messages.Payment;

/// <summary>The mock gateway authorized the payment. Ordering confirms the order.</summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
/// <param name="PaymentId">Payment identity, for a later void.</param>
/// <param name="Amount">Authorized amount.</param>
public sealed record PaymentAuthorized(Guid OrderId, Guid PaymentId, decimal Amount);

/// <summary>The payment did not go through. Ordering cancels the order with <c>PaymentFailed</c>.</summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
/// <param name="Reason">Why the payment failed.</param>
public sealed record PaymentFailed(Guid OrderId, string Reason);

/// <summary>Charge an order. Idempotent per <paramref name="OrderId"/>.</summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
/// <param name="CustomerId">Who pays.</param>
/// <param name="Amount">How much.</param>
/// <param name="Currency">In which currency.</param>
public sealed record AuthorizePayment(Guid OrderId, string CustomerId, decimal Amount, string Currency);

/// <summary>Undo an authorization when the saga aborts. Idempotent per <paramref name="OrderId"/>.</summary>
/// <param name="OrderId">Order id; also the correlation id.</param>
public sealed record VoidPayment(Guid OrderId);
