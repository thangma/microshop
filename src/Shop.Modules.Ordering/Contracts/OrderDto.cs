namespace Shop.Modules.Ordering.Contracts;

/// <summary>An order as <c>docs/CONTRACTS.md</c> section 2 returns it.</summary>
/// <param name="OrderId">Order id.</param>
/// <param name="Status">One of <c>Pending</c>, <c>Confirmed</c>, <c>Cancelled</c>.</param>
/// <param name="CancelReason">Why it was cancelled, when it was.</param>
/// <param name="Lines">What was ordered.</param>
/// <param name="Subtotal">Sum of the lines.</param>
/// <param name="DiscountAmount">Discount applied at checkout.</param>
/// <param name="Total">What the customer pays.</param>
/// <param name="Currency">Currency.</param>
/// <param name="CreatedAt">When the order was created, UTC.</param>
public sealed record OrderDto(
    Guid OrderId,
    string Status,
    string? CancelReason,
    IReadOnlyList<OrderLineDto> Lines,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal Total,
    string Currency,
    DateTimeOffset CreatedAt);

/// <summary>One line of an order.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Quantity">Units ordered.</param>
/// <param name="UnitPrice">Price per unit at checkout.</param>
public sealed record OrderLineDto(Guid ProductId, int Quantity, decimal UnitPrice);

/// <summary>A page of orders, newest first.</summary>
/// <param name="Items">Orders on this page.</param>
/// <param name="Total">Orders the customer has in total.</param>
/// <param name="Page">1-based page number.</param>
/// <param name="PageSize">Page size.</param>
public sealed record OrderPage(IReadOnlyList<OrderDto> Items, int Total, int Page, int PageSize);
