namespace Shop.Modules.Cart.Contracts;

/// <summary>A cart as the API returns it; money is derived from the lines on every read.</summary>
/// <param name="CartId">Cart id.</param>
/// <param name="Status"><c>Open</c> or <c>CheckingOut</c>.</param>
/// <param name="Items">The lines, in the order they were added.</param>
/// <param name="Subtotal">Sum of the line totals.</param>
/// <param name="DiscountCode">Applied code, or <c>null</c>.</param>
/// <param name="DiscountAmount">What the code takes off, zero when it does not apply (yet).</param>
/// <param name="Total">Subtotal minus <paramref name="DiscountAmount"/>.</param>
/// <param name="Currency">Currency of the cart.</param>
/// <param name="ItemCount">Number of units, not lines.</param>
public sealed record CartDto(
    Guid CartId,
    string Status,
    IReadOnlyList<CartItemDto> Items,
    decimal Subtotal,
    string? DiscountCode,
    decimal DiscountAmount,
    decimal Total,
    string Currency,
    int ItemCount);

/// <summary>One cart line.</summary>
/// <param name="ProductId">Product id in Catalog.</param>
/// <param name="Sku">SKU as Catalog reported it when the line was written.</param>
/// <param name="Name">Name as Catalog reported it when the line was written.</param>
/// <param name="UnitPrice">Price snapshot; checkout re-prices from Catalog.</param>
/// <param name="Quantity">Units.</param>
/// <param name="LineTotal">Unit price times quantity.</param>
/// <param name="Currency">Currency of the line.</param>
public sealed record CartItemDto(
    Guid ProductId,
    string Sku,
    string Name,
    decimal UnitPrice,
    int Quantity,
    decimal LineTotal,
    string Currency);

/// <summary>Body of <c>PUT /api/v1/cart/items/{productId}</c>.</summary>
/// <param name="Quantity">Units wanted; 0 removes the line.</param>
public sealed record UpdateCartItemRequest(int? Quantity);

/// <summary>Body of <c>POST /api/v1/cart/discount</c>.</summary>
/// <param name="Code">Discount code, for example <c>WELCOME10</c>.</param>
public sealed record ApplyDiscountRequest(string? Code);
