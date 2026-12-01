using Microsoft.EntityFrameworkCore;
using Shop.Messages.Cart;

namespace Shop.Modules.Ordering.Data;

/// <summary>
/// The order row, as the saga writes it: created when the saga starts and moved to its final status
/// when the saga decides the outcome. The saga is the only writer, so a message can never be handled
/// by two handlers racing for the same transaction (docs/QUESTIONS.md Q15).
/// </summary>
public interface IOrderStore
{
    /// <summary>Creates the order and its lines if the id is new; a replay changes nothing.</summary>
    /// <param name="checkout">The checkout that started the order.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task CreateAsync(CheckoutRequested checkout, CancellationToken cancellationToken);

    /// <summary>Writes an absolute status, so a replayed decision is harmless.</summary>
    /// <param name="orderId">The order.</param>
    /// <param name="status">Where the order ended up.</param>
    /// <param name="cancelReason">Why it was cancelled, or <c>null</c> when confirmed.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task SetStatusAsync(Guid orderId, OrderStatus status, string? cancelReason, CancellationToken cancellationToken);
}

/// <summary><see cref="IOrderStore"/> over the Ordering schema.</summary>
public sealed class OrderStore(OrderingDbContext db) : IOrderStore
{
    /// <inheritdoc />
    public async Task CreateAsync(CheckoutRequested checkout, CancellationToken cancellationToken)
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
    public async Task SetStatusAsync(
        Guid orderId,
        OrderStatus status,
        string? cancelReason,
        CancellationToken cancellationToken)
    {
        Order? order = await db.Orders
            .FirstOrDefaultAsync(candidate => candidate.Id == orderId, cancellationToken)
            .ConfigureAwait(false);

        if (order is null || order.Status == status)
        {
            return;
        }

        order.Status = status;
        order.CancelReason = cancelReason;
        order.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
