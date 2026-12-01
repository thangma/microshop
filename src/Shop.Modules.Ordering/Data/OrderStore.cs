using Microsoft.EntityFrameworkCore;
using Shop.Messages.Cart;

namespace Shop.Modules.Ordering.Data;

/// <summary>Which deadline of an order ran out.</summary>
public enum OrderTimer
{
    /// <summary>The order as a whole.</summary>
    Order,

    /// <summary>The payment.</summary>
    Payment,
}

/// <summary>One order whose deadline is due.</summary>
/// <param name="OrderId">The order.</param>
/// <param name="Timer">Which deadline ran out.</param>
public sealed record DueTimer(Guid OrderId, OrderTimer Timer);

/// <summary>
/// The order row, as the saga writes it: created when the saga starts, moved to its final status when
/// the saga decides the outcome, and carrying the two deadlines the order is waiting on. The saga is
/// the only writer, so a message is never handled by two handlers racing for the same transaction
/// (docs/QUESTIONS.md Q15).
/// </summary>
public interface IOrderStore
{
    /// <summary>Creates the order and its lines if the id is new; a replay changes nothing.</summary>
    /// <param name="checkout">The checkout that started the order.</param>
    /// <param name="orderDeadline">When the order as a whole runs out of time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task CreateAsync(CheckoutRequested checkout, DateTimeOffset orderDeadline, CancellationToken cancellationToken);

    /// <summary>Arms the order deadline, at the start and again for the tombstone window.</summary>
    /// <param name="orderId">The order.</param>
    /// <param name="orderDeadline">When the order as a whole runs out of time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task ArmOrderAsync(Guid orderId, DateTimeOffset orderDeadline, CancellationToken cancellationToken);

    /// <summary>Arms the payment deadline, which starts when the stock is held.</summary>
    /// <param name="orderId">The order.</param>
    /// <param name="paymentDeadline">When the payment runs out of time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task ArmPaymentAsync(Guid orderId, DateTimeOffset paymentDeadline, CancellationToken cancellationToken);

    /// <summary>Writes an absolute status, so a replayed decision is harmless.</summary>
    /// <param name="orderId">The order.</param>
    /// <param name="status">Where the order ended up.</param>
    /// <param name="cancelReason">Why it was cancelled, or <c>null</c> when confirmed.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task SetStatusAsync(Guid orderId, OrderStatus status, string? cancelReason, CancellationToken cancellationToken);

    /// <summary>The pending orders whose deadline has passed, at most one batch.</summary>
    /// <param name="now">The instant to compare the deadlines against.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The due timers, oldest deadline first.</returns>
    Task<IReadOnlyList<DueTimer>> DueAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Forgets a deadline that has been fired, so the same order never fires twice.</summary>
    /// <param name="orderId">The order.</param>
    /// <param name="timer">Which deadline fired.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task ClearAsync(Guid orderId, OrderTimer timer, CancellationToken cancellationToken);
}

/// <summary><see cref="IOrderStore"/> over the Ordering schema.</summary>
public sealed class OrderStore(OrderingDbContext db) : IOrderStore
{
    /// <summary>How many due orders one sweep takes, so a backlog cannot be read in one query.</summary>
    public const int DueBatch = 50;

    /// <inheritdoc />
    public async Task CreateAsync(
        CheckoutRequested checkout,
        DateTimeOffset orderDeadline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkout);

        if (await db.Orders.AnyAsync(order => order.Id == checkout.OrderId, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;

        var order = new Order
        {
            Id = checkout.OrderId,
            CustomerId = checkout.CustomerId,
            Status = OrderStatus.Pending,
            Subtotal = checkout.Subtotal,
            DiscountAmount = checkout.DiscountAmount,
            Total = checkout.Total,
            Currency = checkout.Currency,
            OrderDeadline = orderDeadline,
            CreatedAt = now,
            UpdatedAt = now,
        };

        // The lines are new rows of a new order: adding them to the collection is enough, and touching
        // both sides here would add them twice (the fix-up trap of P2.2).
        foreach (CheckoutLine line in checkout.Lines)
        {
            order.Lines.Add(new OrderLine
            {
                OrderId = order.Id,
                ProductId = line.ProductId,
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
            });
        }

        db.Orders.Add(order);

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ArmOrderAsync(Guid orderId, DateTimeOffset orderDeadline, CancellationToken cancellationToken)
    {
        Order? order = await FindAsync(orderId, cancellationToken).ConfigureAwait(false);

        if (order is null)
        {
            return;
        }

        order.OrderDeadline = orderDeadline;
        order.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ArmPaymentAsync(Guid orderId, DateTimeOffset paymentDeadline, CancellationToken cancellationToken)
    {
        Order? order = await FindAsync(orderId, cancellationToken).ConfigureAwait(false);

        if (order is null || order.Status != OrderStatus.Pending)
        {
            return;
        }

        order.PaymentDeadline = paymentDeadline;
        order.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SetStatusAsync(
        Guid orderId,
        OrderStatus status,
        string? cancelReason,
        CancellationToken cancellationToken)
    {
        Order? order = await FindAsync(orderId, cancellationToken).ConfigureAwait(false);

        if (order is null || order.Status == status)
        {
            return;
        }

        order.Status = status;
        order.CancelReason = cancelReason;
        order.UpdatedAt = DateTimeOffset.UtcNow;

        // The order is no longer waiting on anything.
        order.PaymentDeadline = null;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DueTimer>> DueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<Order> due = await db.Orders
            .AsNoTracking()
            .Where(order => order.OrderDeadline <= now
                || (order.PaymentDeadline != null && order.PaymentDeadline <= now))
            .OrderBy(order => order.OrderDeadline)
            .Take(DueBatch)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // The payment deadline fires first when both are due: the order as a whole has more slack, and
        // the payment reason is the more useful one to report.
        return
        [
            .. due.Select(order => new DueTimer(
                order.Id,
                order.PaymentDeadline <= now ? OrderTimer.Payment : OrderTimer.Order)),
        ];
    }

    /// <inheritdoc />
    public async Task ClearAsync(Guid orderId, OrderTimer timer, CancellationToken cancellationToken)
    {
        Order? order = await FindAsync(orderId, cancellationToken).ConfigureAwait(false);

        if (order is null)
        {
            return;
        }

        if (timer == OrderTimer.Payment)
        {
            order.PaymentDeadline = null;
        }
        else
        {
            // The order deadline is the backstop: once it fired there is nothing left to wait for.
            order.OrderDeadline = DateTimeOffset.MaxValue;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task<Order?> FindAsync(Guid orderId, CancellationToken cancellationToken) =>
        db.Orders.FirstOrDefaultAsync(candidate => candidate.Id == orderId, cancellationToken);
}
