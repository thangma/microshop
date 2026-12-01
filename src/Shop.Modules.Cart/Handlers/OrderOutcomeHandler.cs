using Microsoft.EntityFrameworkCore;
using Shop.Messages.Ordering;
using Shop.Modules.Cart.Data;
using Wolverine.Attributes;

namespace Shop.Modules.Cart.Handlers;

/// <summary>
/// What the end of an order does to the cart. Delivery is at-least-once, so both handlers have to be
/// safe on replay: clearing an empty cart and reopening an open cart are no-ops, which is why
/// idempotency here is a property of the state machine rather than a bookkeeping table.
/// </summary>
public static class OrderOutcomeHandler
{
    /// <summary>Clears the cart and reopens it: the next order starts from an empty cart.</summary>
    /// <param name="message">The confirmed order.</param>
    /// <param name="db">Cart database.</param>
    [Transactional(typeof(CartDbContext))]
    public static async Task Handle(OrderConfirmed message, CartDbContext db)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(db);

        ShoppingCart? cart = await CartStore.FindAsync(db, message.CustomerId, CancellationToken.None).ConfigureAwait(false);

        if (cart is null || (cart.Status == CartStatus.Open && cart.Items.Count == 0 && cart.DiscountCode is null))
        {
            return;
        }

        // A set-based delete: delivery is at-least-once, and a duplicate that finds the lines already
        // gone must not become a row-count concurrency exception on its way to the dead letter queue.
        await db.Items
            .Where(item => item.CartId == cart.Id)
            .ExecuteDeleteAsync(CancellationToken.None)
            .ConfigureAwait(false);

        cart.Status = CartStatus.Open;
        cart.DiscountCode = null;
        cart.UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Reopens the cart after a cancelled order, keeping the lines for another attempt.</summary>
    /// <param name="message">The cancelled order.</param>
    /// <param name="db">Cart database.</param>
    [Transactional(typeof(CartDbContext))]
    public static async Task Handle(OrderCancelled message, CartDbContext db)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(db);

        ShoppingCart? cart = await CartStore.FindAsync(db, message.CustomerId, CancellationToken.None).ConfigureAwait(false);

        if (cart is null || cart.Status == CartStatus.Open)
        {
            return;
        }

        cart.Status = CartStatus.Open;
        cart.UpdatedAt = DateTimeOffset.UtcNow;
    }
}
