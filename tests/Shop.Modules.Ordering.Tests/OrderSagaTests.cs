using Shop.Messages.Cart;
using Shop.Messages.Catalog;
using Shop.Messages.Ordering;
using Shop.Messages.Payment;
using Shop.Modules.Ordering.Sagas;
using Shouldly;
using Wolverine;
using Xunit;
using DueTimer = Shop.Modules.Ordering.Data.DueTimer;
using IOrderStore = Shop.Modules.Ordering.Data.IOrderStore;
using OrderStatus = Shop.Modules.Ordering.Data.OrderStatus;
using OrderTimer = Shop.Modules.Ordering.Data.OrderTimer;

namespace Shop.Modules.Ordering.Tests;

/// <summary>
/// P4.4: every row of the saga table in docs/ARCHITECTURE.md section 7, driven directly against the
/// saga object. No host, no broker, no database: a transition is a state change, the messages it asks
/// for and the order status it writes, so that is exactly what is asserted - including that a
/// duplicate changes nothing.
/// </summary>
[Trait("Category", "Unit")]
public sealed class OrderSagaTests
{
    private static readonly Guid _orderId = Guid.Parse("0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e6f");
    private static readonly Guid _productId = Guid.Parse("0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e71");

    private static readonly OrderingOptions _options = new()
    {
        PaymentTimeoutSeconds = 120,
        SagaTimeoutSeconds = 300,
        TombstoneSeconds = 60,
    };

    [Fact]
    public async Task Start_WritesTheOrderReservesTheStockAndArmsTheSagaTimeout()
    {
        var orders = new RecordingOrders();
        DateTimeOffset before = DateTimeOffset.UtcNow;

        (Order saga, OutgoingMessages sent) = await StartedAsync(Checkout(2), orders);

        saga.Id.ShouldBe(_orderId);
        saga.State.ShouldBe(OrderSagaState.AwaitingStock);
        saga.IsCompleted().ShouldBeFalse();

        orders.Created.ShouldBe([_orderId]);

        sent.Count.ShouldBe(1);
        sent.OfType<ReserveStock>().ShouldHaveSingleItem().Lines.ShouldBe([new StockLine(_productId, 2)]);

        RecordedDeadline deadline = orders.Deadlines.ShouldHaveSingleItem();

        deadline.Timer.ShouldBe(OrderTimer.Order);
        deadline.OrderId.ShouldBe(_orderId);
        deadline.At.ShouldBeGreaterThan(before.AddSeconds(295));
        deadline.At.ShouldBeLessThan(before.AddSeconds(305));
    }

    [Fact]
    public async Task StockReserved_ChargesTheCustomerAndArmsThePaymentTimeout()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        OutgoingMessages sent = await saga.Handle(new StockReserved(_orderId), _options, orders, CancellationToken.None);

        saga.State.ShouldBe(OrderSagaState.AwaitingPayment);
        orders.Statuses.ShouldBeEmpty();

        AuthorizePayment authorize = sent.OfType<AuthorizePayment>().ShouldHaveSingleItem();

        authorize.OrderId.ShouldBe(_orderId);
        authorize.CustomerId.ShouldBe("alice");
        authorize.Amount.ShouldBe(200000m);
        authorize.Currency.ShouldBe("VND");

        RecordedDeadline deadline = orders.Deadlines.Last();

        deadline.Timer.ShouldBe(OrderTimer.Payment);
        deadline.OrderId.ShouldBe(_orderId);
        deadline.At.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddSeconds(115));
        deadline.At.ShouldBeLessThan(DateTimeOffset.UtcNow.AddSeconds(125));
    }

    [Fact]
    public async Task StockReservationFailed_CancelsTheOrderOutOfStock()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        OutgoingMessages sent = await saga.Handle(
            new StockReservationFailed(_orderId, "OutOfStock", [_productId]),
            _options,
            orders,
            CancellationToken.None);

        saga.State.ShouldBe(OrderSagaState.Cancelled);

        // The row outlives the decision by the tombstone window, which is what voids a late payment.
        saga.IsCompleted().ShouldBeFalse();
        orders.Deadlines.Last().Timer.ShouldBe(OrderTimer.Order);

        orders.Statuses.ShouldBe([new RecordedStatus(_orderId, OrderStatus.Cancelled, "OutOfStock")]);

        OrderCancelled cancelled = sent.OfType<OrderCancelled>().ShouldHaveSingleItem();

        cancelled.OrderId.ShouldBe(_orderId);
        cancelled.Reason.ShouldBe("OutOfStock");
        cancelled.CustomerId.ShouldBe("alice");
    }

    [Fact]
    public async Task PaymentAuthorized_ConfirmsTheOrderWithItsLines()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        await saga.Handle(new StockReserved(_orderId), _options, orders, CancellationToken.None);

        OutgoingMessages sent = await saga.Handle(
            new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m),
            _options,
            orders,
            CancellationToken.None);

        saga.State.ShouldBe(OrderSagaState.Confirmed);
        saga.IsCompleted().ShouldBeFalse();

        orders.Statuses.ShouldBe([new RecordedStatus(_orderId, OrderStatus.Confirmed, null)]);

        OrderConfirmed confirmed = sent.OfType<OrderConfirmed>().ShouldHaveSingleItem();

        confirmed.OrderId.ShouldBe(_orderId);
        confirmed.CustomerId.ShouldBe("alice");
        confirmed.Lines.ShouldBe([new OrderedLine(_productId, 2)]);
    }

    [Fact]
    public async Task PaymentFailed_ReleasesTheStockAndWaits()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        await saga.Handle(new StockReserved(_orderId), _options, orders, CancellationToken.None);

        OutgoingMessages sent = saga.Handle(new PaymentFailed(_orderId, "MockDeclined"));

        saga.State.ShouldBe(OrderSagaState.Releasing);
        saga.CancelReason.ShouldBe("PaymentFailed");
        saga.IsCompleted().ShouldBeFalse();
        sent.OfType<ReleaseStock>().ShouldHaveSingleItem().OrderId.ShouldBe(_orderId);

        // The order is only cancelled once the stock is actually back.
        orders.Statuses.ShouldBeEmpty();
    }

    [Fact]
    public async Task PaymentTimeout_ReleasesTheStockWithItsOwnReason()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        await saga.Handle(new StockReserved(_orderId), _options, orders, CancellationToken.None);

        OutgoingMessages sent = saga.Handle(new OrderPaymentTimeout(_orderId, TimeSpan.FromSeconds(120)));

        saga.State.ShouldBe(OrderSagaState.Releasing);
        saga.CancelReason.ShouldBe("PaymentTimeout");
        sent.OfType<ReleaseStock>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SagaTimeout_DeletesTheTombstoneOfAFinishedOrder()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        await saga.Handle(new StockReserved(_orderId), _options, orders, CancellationToken.None);
        await saga.Handle(
            new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m),
            _options,
            orders,
            CancellationToken.None);

        saga.State.ShouldBe(OrderSagaState.Confirmed);
        saga.IsCompleted().ShouldBeFalse();

        saga.Handle(new OrderSagaTimeout(_orderId, TimeSpan.FromSeconds(60))).ShouldBeEmpty();

        saga.IsCompleted().ShouldBeTrue();
    }

    [Fact]
    public async Task SagaTimeout_ReleasesTheStockEvenBeforeThePaymentWasAsked()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        OutgoingMessages sent = saga.Handle(new OrderSagaTimeout(_orderId, TimeSpan.FromSeconds(300)));

        saga.State.ShouldBe(OrderSagaState.Releasing);
        saga.CancelReason.ShouldBe("SagaTimeout");
        sent.OfType<ReleaseStock>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task StockReleased_CancelsTheOrderWithTheReasonItWasReleasedFor()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        await saga.Handle(new StockReserved(_orderId), _options, orders, CancellationToken.None);
        saga.Handle(new PaymentFailed(_orderId, "MockDeclined"));

        OutgoingMessages sent = await saga.Handle(new StockReleased(_orderId), _options, orders, CancellationToken.None);

        saga.State.ShouldBe(OrderSagaState.Cancelled);
        sent.OfType<OrderCancelled>().ShouldHaveSingleItem().Reason.ShouldBe("PaymentFailed");

        orders.Statuses.ShouldBe([new RecordedStatus(_orderId, OrderStatus.Cancelled, "PaymentFailed")]);
    }

    [Fact]
    public async Task LatePaymentAuthorized_IsVoidedInsteadOfConfirming()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        await saga.Handle(new StockReserved(_orderId), _options, orders, CancellationToken.None);
        saga.Handle(new PaymentFailed(_orderId, "MockDeclined"));

        OutgoingMessages sent = await saga.Handle(
            new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m),
            _options,
            orders,
            CancellationToken.None);

        // The order is still being cancelled, and the money must not stay taken.
        saga.State.ShouldBe(OrderSagaState.Releasing);
        saga.IsCompleted().ShouldBeFalse();
        sent.Count.ShouldBe(1);
        sent.OfType<VoidPayment>().ShouldHaveSingleItem().OrderId.ShouldBe(_orderId);
        orders.Statuses.ShouldBeEmpty();
    }

    [Fact]
    public async Task DuplicateMessages_ChangeNothing()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        await saga.Handle(new StockReserved(_orderId), _options, orders, CancellationToken.None);

        // A repeated reservation is ignored once the saga moved on: at-least-once delivery makes the
        // duplicates the normal case. (A repeated timeout is not a duplicate - it is the timeout.)
        (await saga.Handle(new StockReserved(_orderId), _options, orders, CancellationToken.None)).ShouldBeEmpty();
        await saga.Handle(
            new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m),
            _options,
            orders,
            CancellationToken.None);

        (await saga.Handle(
            new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m),
            _options,
            orders,
            CancellationToken.None)).ShouldBeEmpty();

        saga.State.ShouldBe(OrderSagaState.Confirmed);
        orders.Statuses.ShouldBe([new RecordedStatus(_orderId, OrderStatus.Confirmed, null)]);
    }

    [Fact]
    public async Task DuplicateCheckout_DoesNothing()
    {
        var orders = new RecordingOrders();
        (Order saga, _) = await StartedAsync(Checkout(2), orders);

        saga.Handle(Checkout(2));

        saga.State.ShouldBe(OrderSagaState.AwaitingStock);
        orders.Created.ShouldBe([_orderId]);
    }

    [Fact]
    public void MessagesForAFinishedOrder_AreIgnoredByNotFound()
    {
        // The saga row is gone once the order is confirmed or cancelled; nothing may throw then.
        Order.NotFound(new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m));
        Order.NotFound(new StockReserved(_orderId));
        Order.NotFound(new StockReleased(_orderId));
        Order.NotFound(new PaymentFailed(_orderId, "MockDeclined"));
        Order.NotFound(new OrderPaymentTimeout(_orderId, TimeSpan.FromSeconds(120)));
        Order.NotFound(new OrderSagaTimeout(_orderId, TimeSpan.FromSeconds(300)));
        Order.NotFound(new StockReservationFailed(_orderId, "OutOfStock", [_productId]));
        Order.NotFound(Checkout(2));
    }

    /// <summary>Starts a saga the way Wolverine does: a fresh instance, then its Start method.</summary>
    private static async Task<(Order Saga, OutgoingMessages Sent)> StartedAsync(
        CheckoutRequested checkout,
        RecordingOrders orders)
    {
        var saga = new Order();

        OutgoingMessages sent = await saga.Start(checkout, _options, orders, CancellationToken.None);

        return (saga, sent);
    }

    private static CheckoutRequested Checkout(int quantity) => new(
        _orderId,
        Guid.Parse("0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e70"),
        "alice",
        [new CheckoutLine(_productId, quantity, 100000m)],
        null,
        200000m,
        0m,
        200000m,
        "VND");

    /// <summary>What the saga asked the order row to become.</summary>
    private sealed record RecordedStatus(Guid OrderId, OrderStatus Status, string? Reason);

    /// <summary>A deadline the saga wrote on the order row.</summary>
    private sealed record RecordedDeadline(OrderTimer Timer, Guid OrderId, DateTimeOffset At);

    /// <summary>The order store without a database: it records what the saga wrote.</summary>
    private sealed class RecordingOrders : IOrderStore
    {
        public List<Guid> Created { get; } = [];

        public List<RecordedStatus> Statuses { get; } = [];

        public List<RecordedDeadline> Deadlines { get; } = [];

        public Task CreateAsync(
            CheckoutRequested checkout,
            DateTimeOffset orderDeadline,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(checkout);

            Created.Add(checkout.OrderId);
            Deadlines.Add(new RecordedDeadline(OrderTimer.Order, checkout.OrderId, orderDeadline));

            return Task.CompletedTask;
        }

        public Task ArmOrderAsync(Guid orderId, DateTimeOffset orderDeadline, CancellationToken cancellationToken)
        {
            Deadlines.Add(new RecordedDeadline(OrderTimer.Order, orderId, orderDeadline));

            return Task.CompletedTask;
        }

        public Task ArmPaymentAsync(Guid orderId, DateTimeOffset paymentDeadline, CancellationToken cancellationToken)
        {
            Deadlines.Add(new RecordedDeadline(OrderTimer.Payment, orderId, paymentDeadline));

            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<DueTimer>> DueAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DueTimer>>([]);

        public Task ClearAsync(Guid orderId, OrderTimer timer, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task SetStatusAsync(
            Guid orderId,
            OrderStatus status,
            string? cancelReason,
            CancellationToken cancellationToken)
        {
            Statuses.Add(new RecordedStatus(orderId, status, cancelReason));

            return Task.CompletedTask;
        }
    }
}
