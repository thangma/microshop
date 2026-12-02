using Microsoft.EntityFrameworkCore;
using Shop.Messages.Catalog;
using Shop.Messages.Ordering;
using Shop.Modules.Catalog.Caching;
using Shop.Modules.Catalog.Data;
using Wolverine;
using Wolverine.Attributes;

namespace Shop.Modules.Catalog.Handlers;

/// <summary>
/// Stock as a two-phase handshake with Ordering (docs/ARCHITECTURE.md sections 4 and 7): a
/// reservation holds units without taking them off hand, <c>OrderConfirmed</c> turns the hold into
/// stock movement, and <c>ReleaseStock</c> gives the units back when the order is cancelled. Rows are
/// keyed by <c>(order_id, product_id)</c> and carry their state, so every message can be replayed.
/// </summary>
public static class StockReservationHandler
{
    /// <summary>
    /// Reserves every line or none of it, and answers with <c>StockReserved</c> or
    /// <c>StockReservationFailed</c>. A replay of the same order answers with its first answer again
    /// and reserves nothing more, because the order already has rows.
    /// </summary>
    /// <param name="message">The request.</param>
    /// <param name="db">Catalog database.</param>
    /// <param name="messaging">Cascading message context.</param>
    [Transactional(typeof(CatalogDbContext))]
    public static async Task Handle(ReserveStock message, CatalogDbContext db, IMessageContext messaging)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(messaging);

        if (await db.Reservations.AnyAsync(row => row.OrderId == message.OrderId).ConfigureAwait(false))
        {
            await messaging.PublishAsync(new StockReserved(message.OrderId)).ConfigureAwait(false);

            return;
        }

        // One line per product: a cart can list the same product twice, availability is counted once.
        Dictionary<Guid, int> wanted = Wanted(message.Lines);

        if (wanted.Count == 0)
        {
            await messaging.PublishAsync(new StockReserved(message.OrderId)).ConfigureAwait(false);

            return;
        }

        List<Guid> products = [.. wanted.Keys];

        // Lock the stock rows for the rest of this transaction, so two orders that arrive at the same
        // instant cannot both pass the availability check and oversell the last unit.
        await db.Database
            .SqlQuery<Guid>($"select product_id as \"Value\" from catalog.stock where product_id = any({products}) for update")
            .ToListAsync()
            .ConfigureAwait(false);

        Dictionary<Guid, int> onHand = await db.Stocks
            .Where(stock => products.Contains(stock.ProductId))
            .ToDictionaryAsync(stock => stock.ProductId, stock => stock.OnHand)
            .ConfigureAwait(false);

        Dictionary<Guid, int> held = await db.Reservations
            .Where(row => products.Contains(row.ProductId) && row.State == ReservationState.Reserved)
            .GroupBy(row => row.ProductId)
            .Select(group => new { ProductId = group.Key, Quantity = group.Sum(row => row.Quantity) })
            .ToDictionaryAsync(row => row.ProductId, row => row.Quantity)
            .ConfigureAwait(false);

        List<Guid> unavailable =
        [
            .. wanted
                .Where(line => onHand.GetValueOrDefault(line.Key) - held.GetValueOrDefault(line.Key) < line.Value)
                .Select(line => line.Key),
        ];

        if (unavailable.Count > 0)
        {
            await messaging
                .PublishAsync(new StockReservationFailed(message.OrderId, "OutOfStock", unavailable))
                .ConfigureAwait(false);

            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;

        foreach ((Guid productId, int quantity) in wanted)
        {
            db.Reservations.Add(new Reservation
            {
                OrderId = message.OrderId,
                ProductId = productId,
                Quantity = quantity,
                State = ReservationState.Reserved,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        await messaging.PublishAsync(new StockReserved(message.OrderId)).ConfigureAwait(false);
    }

    /// <summary>
    /// Gives the held units back and marks the rows <c>Released</c>. A replay finds no hold left and
    /// still answers <c>StockReleased</c>, which is what the saga is waiting for.
    /// </summary>
    /// <param name="message">The request.</param>
    /// <param name="db">Catalog database.</param>
    /// <param name="messaging">Cascading message context.</param>
    [Transactional(typeof(CatalogDbContext))]
    public static async Task Handle(ReleaseStock message, CatalogDbContext db, IMessageContext messaging)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(messaging);

        await db.Database
            .SqlQuery<Guid>($"select product_id as \"Value\" from catalog.reservations where order_id = {message.OrderId} and state = 'Reserved' for update")
            .ToListAsync()
            .ConfigureAwait(false);

        List<Reservation> held = await db.Reservations
            .Where(row => row.OrderId == message.OrderId && row.State == ReservationState.Reserved)
            .ToListAsync()
            .ConfigureAwait(false);

        DateTimeOffset now = DateTimeOffset.UtcNow;

        foreach (Reservation reservation in held)
        {
            reservation.State = ReservationState.Released;
            reservation.UpdatedAt = now;
        }

        await messaging.PublishAsync(new StockReleased(message.OrderId)).ConfigureAwait(false);
    }

    /// <summary>
    /// Commits the hold: the units leave the warehouse and the rows become <c>Committed</c>. Called
    /// for every <c>OrderConfirmed</c>, so a replay must not decrement twice - it finds no row still
    /// <c>Reserved</c> and stops.
    /// </summary>
    /// <param name="message">The confirmed order.</param>
    /// <param name="db">Catalog database.</param>
    /// <param name="cache">Product cache, which holds the <c>onHand</c> this changes.</param>
    [Transactional(typeof(CatalogDbContext))]
    public static async Task Handle(OrderConfirmed message, CatalogDbContext db, IProductCache cache)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(cache);

        // Lock the holds before deciding: a redelivered `OrderConfirmed` (Wolverine is at-least-once
        // and a slow ack is enough to duplicate it) runs on another connection, and without the lock
        // both transactions read `Reserved` and both take the units off the shelf - one confirmed
        // order of two units left `on_hand` short by four on a loaded gate (docs/QUESTIONS.md Q27).
        await db.Database
            .SqlQuery<Guid>($"select product_id as \"Value\" from catalog.reservations where order_id = {message.OrderId} and state = 'Reserved' for update")
            .ToListAsync()
            .ConfigureAwait(false);

        List<Reservation> held = await db.Reservations
            .Where(row => row.OrderId == message.OrderId && row.State == ReservationState.Reserved)
            .ToListAsync()
            .ConfigureAwait(false);

        if (held.Count == 0)
        {
            return;
        }

        List<Guid> products = [.. held.Select(row => row.ProductId).Distinct()];
        List<Stock> stocks = await db.Stocks
            .Where(stock => products.Contains(stock.ProductId))
            .ToListAsync()
            .ConfigureAwait(false);

        DateTimeOffset now = DateTimeOffset.UtcNow;

        foreach (Reservation reservation in held)
        {
            Stock? stock = stocks.FirstOrDefault(candidate => candidate.ProductId == reservation.ProductId);

            if (stock is not null)
            {
                stock.OnHand = Math.Max(0, stock.OnHand - reservation.Quantity);
            }

            reservation.State = ReservationState.Committed;
            reservation.UpdatedAt = now;
        }

        // A cached product carries onHand, so every product this order spent has to be evicted.
        foreach (Guid productId in products)
        {
            await cache.EvictAsync(productId, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static Dictionary<Guid, int> Wanted(IReadOnlyList<StockLine> lines) =>
        lines
            .GroupBy(line => line.ProductId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));
}
