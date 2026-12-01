using Microsoft.EntityFrameworkCore;
using Shop.Messages.Ordering;
using Shop.Modules.Ordering.Data;
using Wolverine.Attributes;

namespace Shop.Modules.Ordering.Handlers;

/// <summary>
/// The order's own read model: the saga publishes the outcome, this handler writes it down. Both
/// handlers are idempotent - they write an absolute status, not a delta - so a replayed event is
/// harmless (the saga itself may be gone by then).
/// </summary>
public static class OrderStatusHandler
{
    /// <summary>Marks the order confirmed.</summary>
    /// <param name="message">The confirmed order.</param>
    /// <param name="db">Ordering database.</param>
    [Transactional(typeof(OrderingDbContext))]
    public static async Task Handle(OrderConfirmed message, OrderingDbContext db)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(db);

        Order? order = await db.Orders
            .FirstOrDefaultAsync(candidate => candidate.Id == message.OrderId)
            .ConfigureAwait(false);

        if (order is null || order.Status == OrderStatus.Confirmed)
        {
            return;
        }

        order.Status = OrderStatus.Confirmed;
        order.CancelReason = null;
        order.UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Marks the order cancelled and records why.</summary>
    /// <param name="message">The cancelled order.</param>
    /// <param name="db">Ordering database.</param>
    [Transactional(typeof(OrderingDbContext))]
    public static async Task Handle(OrderCancelled message, OrderingDbContext db)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(db);

        Order? order = await db.Orders
            .FirstOrDefaultAsync(candidate => candidate.Id == message.OrderId)
            .ConfigureAwait(false);

        if (order is null || order.Status == OrderStatus.Cancelled)
        {
            return;
        }

        order.Status = OrderStatus.Cancelled;
        order.CancelReason = message.Reason;
        order.UpdatedAt = DateTimeOffset.UtcNow;
    }
}
