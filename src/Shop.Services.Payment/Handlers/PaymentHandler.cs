using Microsoft.EntityFrameworkCore;
using Shop.Messages.Payment;
using Shop.Services.Payment.Data;
using Shop.Services.Payment.Mock;
using Wolverine;
using Wolverine.Attributes;

namespace Shop.Services.Payment.Handlers;

/// <summary>
/// The mock gateway. It answers <c>AuthorizePayment</c> the way the behavior switch says (success,
/// fail, timeout, random) and publishes exactly one event, in the same transaction as the payment
/// row - the outbox is what makes "charged and answered" one step.
/// </summary>
public static class PaymentHandler
{
    /// <summary>
    /// Authorizes or declines an order. The order id is the primary key of the payment, so a replay
    /// answers with the payment that already exists instead of charging the customer twice.
    /// </summary>
    /// <param name="message">The request.</param>
    /// <param name="db">Payment database.</param>
    /// <param name="behavior">The mock's current behavior.</param>
    /// <param name="messaging">Cascading message context.</param>
    [Transactional(typeof(PaymentDbContext))]
    public static async Task Handle(
        AuthorizePayment message,
        PaymentDbContext db,
        MockPaymentBehaviorStore behavior,
        IMessageContext messaging)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(behavior);
        ArgumentNullException.ThrowIfNull(messaging);

        PaymentRecord? existing = await db.Payments
            .FirstOrDefaultAsync(payment => payment.OrderId == message.OrderId)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            await Answer(existing, messaging).ConfigureAwait(false);

            return;
        }

        MockPaymentBehavior current = behavior.Current;

        if (current.Mode == MockMode.Timeout)
        {
            // The point of this mode: nothing is written and nothing is published, so the saga's
            // payment timeout is the only thing that ends the wait.
            return;
        }

        if (current.DelayMs > 0)
        {
            await Task.Delay(current.DelayMs).ConfigureAwait(false);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool declined = current.Mode == MockMode.Fail
            || (current.Mode == MockMode.Random && Random.Shared.NextDouble() < current.FailRate);

        var payment = new PaymentRecord
        {
            OrderId = message.OrderId,
            PaymentId = Guid.CreateVersion7(),
            CustomerId = message.CustomerId,
            Amount = message.Amount,
            Currency = message.Currency,
            State = declined ? PaymentState.Failed : PaymentState.Authorized,
            Reason = declined ? "MockDeclined" : null,
            CreatedAt = now,
            UpdatedAt = now,
        };

        db.Payments.Add(payment);

        await Answer(payment, messaging).ConfigureAwait(false);
    }

    /// <summary>
    /// Voids an authorization when the saga aborts. A missing payment or one that already failed has
    /// nothing to void, so the handler is a no-op there; <c>VoidPayment</c> publishes no event.
    /// </summary>
    /// <param name="message">The request.</param>
    /// <param name="db">Payment database.</param>
    [Transactional(typeof(PaymentDbContext))]
    public static async Task Handle(VoidPayment message, PaymentDbContext db)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(db);

        PaymentRecord? payment = await db.Payments
            .FirstOrDefaultAsync(candidate => candidate.OrderId == message.OrderId)
            .ConfigureAwait(false);

        if (payment is null || payment.State != PaymentState.Authorized)
        {
            return;
        }

        payment.State = PaymentState.Voided;
        payment.UpdatedAt = DateTimeOffset.UtcNow;
    }

    private static ValueTask Answer(PaymentRecord payment, IMessageContext messaging) => payment.State switch
    {
        PaymentState.Authorized => messaging.PublishAsync(
            new PaymentAuthorized(payment.OrderId, payment.PaymentId, payment.Amount)),
        PaymentState.Failed => messaging.PublishAsync(
            new PaymentFailed(payment.OrderId, payment.Reason ?? "MockDeclined")),

        // A voided payment has already been answered; a late replay must not answer a second time.
        _ => ValueTask.CompletedTask,
    };
}
