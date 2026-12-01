using Wolverine;

namespace Shop.Modules.Ordering.Sagas;

/// <summary>
/// The payment did not arrive in time. It is a timer inside Ordering, not a message another module
/// could send, so it stays out of <c>Shop.Messages</c> and out of the published contract.
/// </summary>
/// <param name="OrderId">Order the timeout belongs to; also the saga id.</param>
/// <param name="Delay">How long to wait before firing, from <see cref="OrderingOptions"/>.</param>
public sealed record OrderPaymentTimeout(Guid OrderId, TimeSpan Delay) : TimeoutMessage(Delay);

/// <summary>The order as a whole ran out of time (docs/ARCHITECTURE.md section 7: 300 s).</summary>
/// <param name="OrderId">Order the timeout belongs to; also the saga id.</param>
/// <param name="Delay">How long to wait before firing, from <see cref="OrderingOptions"/>.</param>
public sealed record OrderSagaTimeout(Guid OrderId, TimeSpan Delay) : TimeoutMessage(Delay);
