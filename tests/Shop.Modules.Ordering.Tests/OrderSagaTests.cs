using Shop.Messages.Cart;
using Shop.Messages.Catalog;
using Shop.Messages.Ordering;
using Shop.Messages.Payment;
using Shop.Modules.Ordering.Sagas;
using Shouldly;
using Wolverine;
using Xunit;

namespace Shop.Modules.Ordering.Tests;

/// <summary>
/// P4.4: every row of the saga table in docs/ARCHITECTURE.md section 7, driven directly against the
/// saga object. No host, no broker, no database: a transition is a state change plus the messages it
/// asks for, so that is exactly what is asserted - including that a duplicate changes nothing.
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
    };

    /// <summary>Starts a saga the way Wolverine does: a fresh instance, then its Start method.</summary>
    private static (Order Saga, OutgoingMessages Sent) Started(CheckoutRequested checkout)
    {
        var saga = new Order();

        return (saga, saga.Start(checkout, _options));
    }

    [Fact]
    public void Start_ReservesTheStockAndArmsTheSagaTimeout()
    {
        (Order saga, OutgoingMessages sent) = Started(Checkout(2));

        saga.Id.ShouldBe(_orderId);
        saga.State.ShouldBe(OrderSagaState.AwaitingStock);
        saga.IsCompleted().ShouldBeFalse();

        sent.Count.ShouldBe(2);
        sent.OfType<ReserveStock>().ShouldHaveSingleItem().Lines.ShouldBe([new StockLine(_productId, 2)]);
        sent.OfType<OrderSagaTimeout>().ShouldHaveSingleItem().Delay.ShouldBe(TimeSpan.FromSeconds(300));
    }

    [Fact]
    public void StockReserved_ChargesTheCustomerAndArmsThePaymentTimeout()
    {
        (Order saga, _) = Started(Checkout(2));

        OutgoingMessages sent = saga.Handle(new StockReserved(_orderId), _options);

        saga.State.ShouldBe(OrderSagaState.AwaitingPayment);

        AuthorizePayment authorize = sent.OfType<AuthorizePayment>().ShouldHaveSingleItem();

        authorize.OrderId.ShouldBe(_orderId);
        authorize.CustomerId.ShouldBe("alice");
        authorize.Amount.ShouldBe(200000m);
        authorize.Currency.ShouldBe("VND");
        sent.OfType<OrderPaymentTimeout>().ShouldHaveSingleItem().Delay.ShouldBe(TimeSpan.FromSeconds(120));
    }

    [Fact]
    public void StockReservationFailed_CancelsTheOrderOutOfStock()
    {
        (Order saga, _) = Started(Checkout(2));

        OutgoingMessages sent = saga.Handle(new StockReservationFailed(_orderId, "OutOfStock", [_productId]));

        saga.State.ShouldBe(OrderSagaState.Cancelled);
        saga.IsCompleted().ShouldBeTrue();

        OrderCancelled cancelled = sent.OfType<OrderCancelled>().ShouldHaveSingleItem();

        cancelled.OrderId.ShouldBe(_orderId);
        cancelled.Reason.ShouldBe("OutOfStock");
        cancelled.CustomerId.ShouldBe("alice");
    }

    [Fact]
    public void PaymentAuthorized_ConfirmsTheOrderWithItsLines()
    {
        (Order saga, _) = Started(Checkout(2));
        saga.Handle(new StockReserved(_orderId), _options);

        OutgoingMessages sent = saga.Handle(new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m));

        saga.State.ShouldBe(OrderSagaState.Confirmed);
        saga.IsCompleted().ShouldBeTrue();

        OrderConfirmed confirmed = sent.OfType<OrderConfirmed>().ShouldHaveSingleItem();

        confirmed.OrderId.ShouldBe(_orderId);
        confirmed.CustomerId.ShouldBe("alice");
        confirmed.Lines.ShouldBe([new OrderedLine(_productId, 2)]);
    }

    [Fact]
    public void PaymentFailed_ReleasesTheStockAndWaits()
    {
        (Order saga, _) = Started(Checkout(2));
        saga.Handle(new StockReserved(_orderId), _options);

        OutgoingMessages sent = saga.Handle(new PaymentFailed(_orderId, "MockDeclined"));

        saga.State.ShouldBe(OrderSagaState.Releasing);
        saga.CancelReason.ShouldBe("PaymentFailed");
        saga.IsCompleted().ShouldBeFalse();
        sent.OfType<ReleaseStock>().ShouldHaveSingleItem().OrderId.ShouldBe(_orderId);
    }

    [Fact]
    public void PaymentTimeout_ReleasesTheStockWithItsOwnReason()
    {
        (Order saga, _) = Started(Checkout(2));
        saga.Handle(new StockReserved(_orderId), _options);

        OutgoingMessages sent = saga.Handle(new OrderPaymentTimeout(_orderId, TimeSpan.FromSeconds(120)));

        saga.State.ShouldBe(OrderSagaState.Releasing);
        saga.CancelReason.ShouldBe("PaymentTimeout");
        sent.OfType<ReleaseStock>().ShouldHaveSingleItem();
    }

    [Fact]
    public void SagaTimeout_ReleasesTheStockEvenBeforeThePaymentWasAsked()
    {
        (Order saga, _) = Started(Checkout(2));

        OutgoingMessages sent = saga.Handle(new OrderSagaTimeout(_orderId, TimeSpan.FromSeconds(300)));

        saga.State.ShouldBe(OrderSagaState.Releasing);
        saga.CancelReason.ShouldBe("SagaTimeout");
        sent.OfType<ReleaseStock>().ShouldHaveSingleItem();
    }

    [Fact]
    public void StockReleased_CancelsTheOrderWithTheReasonItWasReleasedFor()
    {
        (Order saga, _) = Started(Checkout(2));
        saga.Handle(new StockReserved(_orderId), _options);
        saga.Handle(new PaymentFailed(_orderId, "MockDeclined"));

        OutgoingMessages sent = saga.Handle(new StockReleased(_orderId));

        saga.State.ShouldBe(OrderSagaState.Cancelled);
        saga.IsCompleted().ShouldBeTrue();
        sent.OfType<OrderCancelled>().ShouldHaveSingleItem().Reason.ShouldBe("PaymentFailed");
    }

    [Fact]
    public void LatePaymentAuthorized_IsVoidedInsteadOfConfirming()
    {
        (Order saga, _) = Started(Checkout(2));
        saga.Handle(new StockReserved(_orderId), _options);
        saga.Handle(new PaymentFailed(_orderId, "MockDeclined"));

        OutgoingMessages sent = saga.Handle(new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m));

        // The order is still being cancelled, and the money must not stay taken.
        saga.State.ShouldBe(OrderSagaState.Releasing);
        saga.IsCompleted().ShouldBeFalse();
        sent.Count.ShouldBe(1);
        sent.OfType<VoidPayment>().ShouldHaveSingleItem().OrderId.ShouldBe(_orderId);
    }

    [Fact]
    public void DuplicateMessages_ChangeNothing()
    {
        (Order saga, _) = Started(Checkout(2));

        saga.Handle(new StockReserved(_orderId), _options);

        // A repeated reservation is ignored once the saga moved on: at-least-once delivery makes the
        // duplicates the normal case. (A repeated timeout is not a duplicate - it is the timeout.)
        saga.Handle(new StockReserved(_orderId), _options).ShouldBeEmpty();
        saga.Handle(new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m));
        saga.Handle(new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m)).ShouldBeEmpty();

        saga.State.ShouldBe(OrderSagaState.Confirmed);
    }

    [Fact]
    public void DuplicateCheckout_DoesNothing()
    {
        (Order saga, _) = Started(Checkout(2));

        saga.Handle(Checkout(2));

        saga.State.ShouldBe(OrderSagaState.AwaitingStock);
    }

    [Fact]
    public void MessagesForAFinishedOrder_AreIgnoredByNotFound()
    {
        // The saga row is gone once the order is confirmed or cancelled; nothing may throw then.
        Order.NotFound(new PaymentAuthorized(_orderId, Guid.CreateVersion7(), 200000m));
        Order.NotFound(new StockReserved(_orderId));
        Order.NotFound(new StockReleased(_orderId));
        Order.NotFound(new PaymentFailed(_orderId, "MockDeclined"));
        Order.NotFound(new StockReservationFailed(_orderId, "OutOfStock", [_productId]));
        Order.NotFound(Checkout(2));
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
}
