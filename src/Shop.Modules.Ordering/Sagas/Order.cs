using Shop.Messages.Cart;
using Shop.Messages.Catalog;
using Shop.Messages.Ordering;
using Shop.Messages.Payment;
using Shop.Modules.Ordering.Data;
using Wolverine;
using Wolverine.Persistence.Sagas;

namespace Shop.Modules.Ordering.Sagas;

/// <summary>Where an order is in the workflow of docs/ARCHITECTURE.md section 7.</summary>
public enum OrderSagaState
{
    AwaitingStock,

    AwaitingPayment,

    Releasing,

    Confirmed,

    Cancelled,
}

/// <summary>
/// The orchestrator of docs/ARCHITECTURE.md section 7: one handler per row of that table. It is named
/// <c>Order</c> on purpose - <see cref="Wolverine.Persistence.Sagas.SagaIdentityAttribute"/> resolves the
/// saga id from a message member called <c>{saga type}Id</c>, so every message of this contract carries
/// <c>OrderId</c> and correlates without an attribute. The saga is the only writer of the order row
/// (<see cref="IOrderStore"/>, docs/QUESTIONS.md Q15): every handler decides what happens next, writes
/// the status that decision implies and returns the messages to send, so the row, the saga state and
/// its consequences commit in one transaction through the outbox.
/// </summary>
public sealed class Order : Saga
{
    public Guid Id { get; set; }

    public OrderSagaState State { get; set; } = OrderSagaState.AwaitingStock;

    public string CustomerId { get; set; } = string.Empty;

    public string? CancelReason { get; set; }

    public List<OrderedLine> Lines { get; set; } = [];

    public decimal Total { get; set; }

    public string Currency { get; set; } = "VND";

    /// <summary>
    /// Starts the saga: take the identity from the checkout, write the order row, ask for the stock
    /// and arm the overall timeout. This mutates the instance Wolverine created for the missing saga,
    /// so the id it inserts is the order id.
    /// </summary>
    /// <param name="message">The checkout that starts an order.</param>
    /// <param name="options">Timeouts.</param>
    /// <param name="orders">The order row this saga owns.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What to send next.</returns>
    public async Task<OutgoingMessages> Start(
        [SagaIdentityFrom(nameof(CheckoutRequested.OrderId))] CheckoutRequested message,
        OrderingOptions options,
        IOrderStore orders,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(orders);

        Id = message.OrderId;
        State = OrderSagaState.AwaitingStock;
        CustomerId = message.CustomerId;
        Lines = [.. message.Lines.Select(line => new OrderedLine(line.ProductId, line.Quantity))];
        Total = message.Total;
        Currency = message.Currency;

        await orders.CreateAsync(message, DateTimeOffset.UtcNow + options.SagaTimeout, cancellationToken)
            .ConfigureAwait(false);

        return
        [
            new ReserveStock(message.OrderId, [.. message.Lines.Select(line => new StockLine(line.ProductId, line.Quantity))]),
        ];
    }

    /// <summary>
    /// A second <c>CheckoutRequested</c> for an order the saga already runs. Checkout is idempotent per
    /// key (S5) and delivery is at-least-once (S6), so this is a normal message that changes nothing.
    /// </summary>
    /// <param name="message">The repeated checkout.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Wolverine matches an existing saga by an instance Handle method; a static one would be read as a Start.")]
    public void Handle([SagaIdentityFrom(nameof(CheckoutRequested.OrderId))] CheckoutRequested message)
    {
        ArgumentNullException.ThrowIfNull(message);
    }

    /// <summary>Stock is held: charge the customer and arm the payment timeout.</summary>
    /// <param name="message">The reservation.</param>
    /// <param name="options">Timeouts.</param>
    /// <param name="orders">The order row this saga owns.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What to send next.</returns>
    public async Task<OutgoingMessages> Handle(
        [SagaIdentityFrom(nameof(StockReserved.OrderId))] StockReserved message,
        OrderingOptions options,
        IOrderStore orders,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(orders);

        if (State != OrderSagaState.AwaitingStock)
        {
            return [];
        }

        State = OrderSagaState.AwaitingPayment;

        await orders.ArmPaymentAsync(Id, DateTimeOffset.UtcNow + options.PaymentTimeout, cancellationToken)
            .ConfigureAwait(false);

        return [new AuthorizePayment(Id, CustomerId, Total, Currency)];
    }

    /// <summary>Nothing is in stock: cancel the order.</summary>
    /// <param name="message">The failed reservation.</param>
    /// <param name="options">Timeouts and the tombstone window.</param>
    /// <param name="orders">The order row this saga owns.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What to send next.</returns>
    public async Task<OutgoingMessages> Handle(
        [SagaIdentityFrom(nameof(StockReservationFailed.OrderId))] StockReservationFailed message,
        OrderingOptions options,
        IOrderStore orders,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(orders);

        if (State != OrderSagaState.AwaitingStock)
        {
            return [];
        }

        CancelReason = "OutOfStock";
        State = OrderSagaState.Cancelled;

        await orders.SetStatusAsync(Id, OrderStatus.Cancelled, CancelReason, cancellationToken).ConfigureAwait(false);
        await ArmTombstoneAsync(options, orders, cancellationToken).ConfigureAwait(false);

        return [new OrderCancelled(Id, CustomerId, "OutOfStock")];
    }

    /// <summary>Paid: confirm the order. An authorization that arrives after a release is voided instead.</summary>
    /// <param name="message">The authorization.</param>
    /// <param name="options">Timeouts and the tombstone window.</param>
    /// <param name="orders">The order row this saga owns.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What to send next.</returns>
    public async Task<OutgoingMessages> Handle(
        [SagaIdentityFrom(nameof(PaymentAuthorized.OrderId))] PaymentAuthorized message,
        OrderingOptions options,
        IOrderStore orders,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(orders);

        if (State is OrderSagaState.Releasing or OrderSagaState.Cancelled)
        {
            // The order was already being released, or is cancelled, when the payment went through:
            // void it instead of confirming an order that no longer exists (S3, Q14).
            return [new VoidPayment(Id)];
        }

        if (State != OrderSagaState.AwaitingPayment)
        {
            return [];
        }

        State = OrderSagaState.Confirmed;

        await orders.SetStatusAsync(Id, OrderStatus.Confirmed, null, cancellationToken).ConfigureAwait(false);
        await ArmTombstoneAsync(options, orders, cancellationToken).ConfigureAwait(false);

        List<OrderedLine> lines = [.. Lines];

        return [new OrderConfirmed(Id, CustomerId, lines)];
    }

    /// <summary>The payment was declined: give the stock back.</summary>
    /// <param name="message">The decline.</param>
    /// <returns>What to send next.</returns>
    public OutgoingMessages Handle([SagaIdentityFrom(nameof(PaymentFailed.OrderId))] PaymentFailed message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Release("PaymentFailed");
    }

    /// <summary>The payment never arrived: give the stock back.</summary>
    /// <param name="timeout">The payment timeout.</param>
    /// <returns>What to send next.</returns>
    public OutgoingMessages Handle(
        [SagaIdentityFrom(nameof(OrderPaymentTimeout.OrderId))] OrderPaymentTimeout timeout)
    {
        ArgumentNullException.ThrowIfNull(timeout);

        return Release("PaymentTimeout");
    }

    /// <summary>
    /// The order ran out of time as a whole: cancel it and give the stock back, or - when the order
    /// already reached its final status - delete the tombstone that outlived the decision.
    /// </summary>
    /// <param name="timeout">The overall timeout.</param>
    /// <returns>What to send next.</returns>
    public OutgoingMessages Handle([SagaIdentityFrom(nameof(OrderSagaTimeout.OrderId))] OrderSagaTimeout timeout)
    {
        ArgumentNullException.ThrowIfNull(timeout);

        if (State is OrderSagaState.Confirmed or OrderSagaState.Cancelled)
        {
            MarkCompleted();

            return [];
        }

        return Release("SagaTimeout");
    }

    /// <summary>The stock is back: the order is cancelled with the reason it was released for.</summary>
    /// <param name="message">The release.</param>
    /// <param name="options">Timeouts and the tombstone window.</param>
    /// <param name="orders">The order row this saga owns.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What to send next.</returns>
    public async Task<OutgoingMessages> Handle(
        [SagaIdentityFrom(nameof(StockReleased.OrderId))] StockReleased message,
        OrderingOptions options,
        IOrderStore orders,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(orders);

        if (State != OrderSagaState.Releasing)
        {
            return [];
        }

        string reason = CancelReason ?? "SagaTimeout";

        State = OrderSagaState.Cancelled;

        await orders.SetStatusAsync(Id, OrderStatus.Cancelled, reason, cancellationToken).ConfigureAwait(false);
        await ArmTombstoneAsync(options, orders, cancellationToken).ConfigureAwait(false);

        return [new OrderCancelled(Id, CustomerId, reason)];
    }

    /// <summary>
    /// An authorization for an order whose saga is gone - the tombstone window of
    /// docs/QUESTIONS.md Q14 has closed. Nothing happens here: the order reached a final state long
    /// ago, and voiding a payment from a handler that cannot see the order status would refund a
    /// customer whose order was confirmed.
    /// </summary>
    /// <param name="message">The late authorization.</param>
    public static void NotFound([SagaIdentityFrom(nameof(PaymentAuthorized.OrderId))] PaymentAuthorized message)
    {
        ArgumentNullException.ThrowIfNull(message);
    }

    /// <summary>A timer for an order whose saga is gone: nothing to do.</summary>
    /// <param name="timeout">The timer.</param>
    public static void NotFound([SagaIdentityFrom(nameof(OrderPaymentTimeout.OrderId))] OrderPaymentTimeout timeout)
    {
        ArgumentNullException.ThrowIfNull(timeout);
    }

    /// <summary>A timer for an order whose saga is gone: nothing to do.</summary>
    /// <param name="timeout">The timer.</param>
    public static void NotFound([SagaIdentityFrom(nameof(OrderSagaTimeout.OrderId))] OrderSagaTimeout timeout)
    {
        ArgumentNullException.ThrowIfNull(timeout);
    }

    /// <summary>A stock event for an order whose saga is gone: nothing to do.</summary>
    /// <param name="message">The message.</param>
    public static void NotFound([SagaIdentityFrom(nameof(StockReserved.OrderId))] StockReserved message)
    {
        ArgumentNullException.ThrowIfNull(message);
    }

    /// <summary>A stock event for an order whose saga is gone: nothing to do.</summary>
    /// <param name="message">The message.</param>
    public static void NotFound([SagaIdentityFrom(nameof(StockReleased.OrderId))] StockReleased message)
    {
        ArgumentNullException.ThrowIfNull(message);
    }

    /// <summary>A failed payment for an order whose saga is gone: nothing to do.</summary>
    /// <param name="message">The message.</param>
    public static void NotFound([SagaIdentityFrom(nameof(PaymentFailed.OrderId))] PaymentFailed message)
    {
        ArgumentNullException.ThrowIfNull(message);
    }

    /// <summary>A reservation failure for an order whose saga is gone: nothing to do.</summary>
    /// <param name="message">The message.</param>
    public static void NotFound(
        [SagaIdentityFrom(nameof(StockReservationFailed.OrderId))] StockReservationFailed message)
    {
        ArgumentNullException.ThrowIfNull(message);
    }

    /// <summary>A repeated checkout for an order whose saga is gone: nothing to do.</summary>
    /// <param name="message">The message.</param>
    public static void NotFound([SagaIdentityFrom(nameof(CheckoutRequested.OrderId))] CheckoutRequested message)
    {
        ArgumentNullException.ThrowIfNull(message);
    }

    /// <summary>Keeps the finished saga alive for the grace window that voids a late payment (Q14).</summary>
    private async Task ArmTombstoneAsync(
        OrderingOptions options,
        IOrderStore orders,
        CancellationToken cancellationToken) =>
        await orders.ArmOrderAsync(Id, DateTimeOffset.UtcNow + options.Tombstone, cancellationToken)
            .ConfigureAwait(false);

    private OutgoingMessages Release(string reason)
    {
        if (State is OrderSagaState.Confirmed or OrderSagaState.Cancelled or OrderSagaState.Releasing)
        {
            // Already releasing, already finished, or a duplicate: the first answer stands.
            return [];
        }

        CancelReason = reason;
        State = OrderSagaState.Releasing;

        return [new ReleaseStock(Id)];
    }
}
