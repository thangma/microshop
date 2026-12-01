using Microsoft.EntityFrameworkCore;
using Shop.Messages.Cart;
using Shop.Modules.Ordering.Data;
using Wolverine.Attributes;

namespace Shop.Modules.Ordering.Handlers;

/// <summary>
/// Creates the order row when a checkout arrives. It runs next to the saga's <c>Start</c>, on the same
/// message: the saga decides the workflow, the order is what the customer can read back.
/// </summary>
public static class OrderHandler
{
    /// <summary>Creates the order, once. A repeated checkout for an id that exists changes nothing.</summary>
    /// <param name="message">The checkout.</param>
    /// <param name="db">Ordering database.</param>
    [Transactional(typeof(OrderingDbContext))]
    public static async Task Handle(CheckoutRequested message, OrderingDbContext db)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(db);

        if (await db.Orders.AnyAsync(order => order.Id == message.OrderId).ConfigureAwait(false))
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;

        var order = new Order
        {
            Id = message.OrderId,
            CustomerId = message.CustomerId,
            Status = OrderStatus.Pending,
            Subtotal = message.Subtotal,
            DiscountAmount = message.DiscountAmount,
            Total = message.Total,
            Currency = message.Currency,
            CreatedAt = now,
            UpdatedAt = now,
        };

        // The lines are new rows of a new order: adding them to the order's collection is enough, and
        // touching both sides here would add them twice (the fix-up trap of P2.2).
        foreach (CheckoutLine line in message.Lines)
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
    }
}
