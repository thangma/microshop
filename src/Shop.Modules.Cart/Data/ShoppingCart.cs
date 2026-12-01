namespace Shop.Modules.Cart.Data;

/// <summary>Where a cart sits in the checkout flow (docs/ARCHITECTURE.md section 4).</summary>
internal enum CartStatus
{
    /// <summary>The customer may add, change and remove lines.</summary>
    Open,

    /// <summary>Checkout started: the cart is frozen until the order is confirmed or cancelled.</summary>
    CheckingOut,
}

/// <summary>
/// One customer's cart. A cart lives in PostgreSQL, not Redis, so the checkout state change and its
/// outbox message can commit together (docs/ARCHITECTURE.md section 4). One row per customer.
/// </summary>
internal sealed class ShoppingCart
{
    public Guid Id { get; set; }

    /// <summary>The token <c>sub</c> claim: the cart belongs to a person, not to a session.</summary>
    public string CustomerId { get; set; } = string.Empty;

    public CartStatus Status { get; set; } = CartStatus.Open;

    /// <summary>Applied discount code, or <c>null</c>. The amount is always derived from the lines.</summary>
    public string? DiscountCode { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<CartItem> Items { get; set; } = [];
}

/// <summary>A line in a cart. The price is a snapshot taken from Catalog when the line was written.</summary>
internal sealed class CartItem
{
    public Guid CartId { get; set; }

    public Guid ProductId { get; set; }

    public string Sku { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public decimal UnitPrice { get; set; }

    public string Currency { get; set; } = "VND";

    public int Quantity { get; set; }

    public ShoppingCart? Cart { get; set; }
}

/// <summary>How a discount code computes its amount.</summary>
internal enum DiscountKind
{
    /// <summary>A percentage of the subtotal.</summary>
    Percent,

    /// <summary>A fixed amount off the subtotal.</summary>
    FixedAmount,
}

/// <summary>A discount code a cart may apply (<c>cart.discount_codes</c>).</summary>
internal sealed class DiscountCode
{
    public string Code { get; set; } = string.Empty;

    public DiscountKind Kind { get; set; }

    /// <summary>Percentage when <see cref="Kind"/> is <see cref="DiscountKind.Percent"/>, else the amount.</summary>
    public decimal Value { get; set; }

    /// <summary>Subtotal the code needs before it applies at all.</summary>
    public decimal MinSubtotal { get; set; }

    public string Currency { get; set; } = "VND";
}

/// <summary>One checkout idempotency key: the same key must return the same order (docs/CONTRACTS.md section 2).</summary>
internal sealed class IdempotencyKey
{
    public string Key { get; set; } = string.Empty;

    public string CustomerId { get; set; } = string.Empty;

    public Guid OrderId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
