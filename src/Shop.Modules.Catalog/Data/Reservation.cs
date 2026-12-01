namespace Shop.Modules.Catalog.Data;

/// <summary>
/// Stock held for one line of an order, table <c>catalog.reservations</c> (docs/ARCHITECTURE.md
/// section 4). The primary key is <c>(order_id, product_id)</c>, which is what makes a replayed
/// <c>ReserveStock</c> a no-op instead of a double reservation, and <see cref="State"/> records how
/// the hold ended, so a released or committed reservation stays visible for the audit trail.
/// </summary>
internal sealed class Reservation
{
    public Guid OrderId { get; set; }

    public Guid ProductId { get; set; }

    public int Quantity { get; set; }

    public ReservationState State { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Life of a reservation: held, then spent by a confirmed order or returned by a release.</summary>
internal enum ReservationState
{
    Reserved,

    Committed,

    Released,
}
