namespace Shop.Modules.Ordering.Data;

/// <summary>An order as the customer placed it, table <c>ordering.orders</c>.</summary>
internal sealed class Order
{
    public Guid Id { get; set; }

    public string CustomerId { get; set; } = string.Empty;

    public OrderStatus Status { get; set; } = OrderStatus.Pending;

    /// <summary>Why the order was cancelled: <c>OutOfStock</c>, <c>PaymentFailed</c>, <c>PaymentTimeout</c>, <c>SagaTimeout</c>.</summary>
    public string? CancelReason { get; set; }

    public decimal Subtotal { get; set; }

    public decimal DiscountAmount { get; set; }

    public decimal Total { get; set; }

    public string Currency { get; set; } = "VND";

    /// <summary>When the whole order runs out of time (docs/ARCHITECTURE.md section 7: 300 s).</summary>
    public DateTimeOffset OrderDeadline { get; set; }

    /// <summary>When the payment runs out of time, or <c>null</c> while the stock is still being reserved.</summary>
    public DateTimeOffset? PaymentDeadline { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<OrderLine> Lines { get; } = [];
}

/// <summary>One line of an order, table <c>ordering.order_lines</c>.</summary>
internal sealed class OrderLine
{
    public Guid OrderId { get; set; }

    public Guid ProductId { get; set; }

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }

    public Order? Order { get; set; }
}

/// <summary>Life of an order. <c>Pending</c> is the only state the saga still works on.</summary>
public enum OrderStatus
{
    Pending,

    Confirmed,

    Cancelled,
}
