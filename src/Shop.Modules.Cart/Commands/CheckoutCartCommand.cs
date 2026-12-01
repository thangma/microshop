namespace Shop.Modules.Cart.Commands;

/// <summary>
/// Turns a customer's cart into an order. The idempotency key comes from the request header of the
/// same name: the same key must always answer with the same <c>orderId</c> (docs/CONTRACTS.md
/// section 2, scenario S5).
/// </summary>
/// <param name="CustomerId">The token <c>sub</c> claim.</param>
/// <param name="IdempotencyKey">The client's key for this checkout attempt.</param>
public sealed record CheckoutCartCommand(string CustomerId, string IdempotencyKey);

/// <summary>Why a checkout did not produce an order.</summary>
public enum CheckoutFailure
{
    /// <summary>The customer has no cart at all.</summary>
    MissingCart,

    /// <summary>The cart has no lines.</summary>
    EmptyCart,

    /// <summary>A line points at a product Catalog no longer knows.</summary>
    ProductUnavailable,
}

/// <summary>What a checkout produced: an order id, or the reason it could not.</summary>
/// <param name="OrderId">The order id, <c>null</c> when the checkout failed.</param>
/// <param name="Failure">The failure, <c>null</c> on success.</param>
/// <param name="UnavailableProductId">The product that made a re-price fail, if that is why.</param>
public sealed record CheckoutResult(Guid? OrderId, CheckoutFailure? Failure, Guid? UnavailableProductId = null)
{
    /// <summary>A successful checkout.</summary>
    /// <param name="orderId">The order id.</param>
    /// <returns>The result.</returns>
    public static CheckoutResult Success(Guid orderId) => new(orderId, null);

    /// <summary>A failed checkout.</summary>
    /// <param name="failure">Why.</param>
    /// <param name="productId">The offending product, when relevant.</param>
    /// <returns>The result.</returns>
    public static CheckoutResult Failed(CheckoutFailure failure, Guid? productId = null) =>
        new(null, failure, productId);
}
