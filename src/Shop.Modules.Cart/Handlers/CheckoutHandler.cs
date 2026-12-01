using Microsoft.EntityFrameworkCore;
using Shop.Messages.Cart;
using Shop.Modules.Cart.Commands;
using Shop.Modules.Cart.Data;
using Shop.Modules.Cart.Domain;
using Shop.Modules.Catalog.PublicApi;
using Wolverine;
using Wolverine.Attributes;

namespace Shop.Modules.Cart.Handlers;

/// <summary>
/// Checkout, inside one transaction: re-price every line from Catalog, freeze the cart, remember the
/// idempotency key and publish <c>CheckoutRequested</c> through the outbox. The middleware saves; the
/// handler never calls <c>SaveChanges</c> (CONVENTIONS section 5).
/// </summary>
public static class CheckoutHandler
{
    /// <summary>Runs the checkout.</summary>
    /// <param name="command">Customer and idempotency key.</param>
    /// <param name="db">Cart database.</param>
    /// <param name="catalog">Catalog prices, read synchronously through the public query interface.</param>
    /// <param name="messaging">Cascading message context.</param>
    /// <returns>The order id, or why there is none.</returns>
    [Transactional(typeof(CartDbContext))]
    public static async Task<CheckoutResult> Handle(
        CheckoutCartCommand command,
        CartDbContext db,
        ICatalogQueries catalog,
        IMessageContext messaging,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(messaging);

        // The same key must answer with the same order, whatever state the cart is in by now - a
        // retry after the first attempt froze the cart still has to see 202 and the same id.
        IdempotencyKey? known = await db.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(key => key.Key == command.IdempotencyKey && key.CustomerId == command.CustomerId, cancellationToken)
            .ConfigureAwait(false);

        if (known is not null)
        {
            return CheckoutResult.Success(known.OrderId);
        }

        ShoppingCart? cart = await CartStore
            .FindAsync(db, command.CustomerId, cancellationToken)
            .ConfigureAwait(false);

        if (cart is null)
        {
            return CheckoutResult.Failed(CheckoutFailure.MissingCart);
        }

        if (cart.Items.Count == 0)
        {
            return CheckoutResult.Failed(CheckoutFailure.EmptyCart);
        }

        List<CheckoutLine> lines = [];
        decimal subtotal = 0m;

        foreach (CartItem item in cart.Items.OrderBy(item => item.Sku, StringComparer.Ordinal))
        {
            CatalogProductSummary? product = await catalog
                .FindProductAsync(item.ProductId, cancellationToken)
                .ConfigureAwait(false);

            if (product is null)
            {
                return CheckoutResult.Failed(CheckoutFailure.ProductUnavailable, item.ProductId);
            }

            // The snapshot on the line is what the customer saw; the order carries today's price.
            lines.Add(new CheckoutLine(product.ProductId, item.Quantity, product.Price));
            subtotal += product.Price * item.Quantity;
        }

        decimal discount = 0m;

        if (!string.IsNullOrEmpty(cart.DiscountCode))
        {
            DiscountCode? rule = await db.DiscountCodes
                .AsNoTracking()
                .FirstOrDefaultAsync(entity => entity.Code == cart.DiscountCode, cancellationToken)
                .ConfigureAwait(false);

            if (rule is not null)
            {
                discount = CartPricing.Discount(rule.Kind, rule.Value, rule.MinSubtotal, subtotal);
            }
        }

        decimal total = CartPricing.Total(subtotal, discount);
        var orderId = Guid.CreateVersion7();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        cart.Status = CartStatus.CheckingOut;
        cart.UpdatedAt = now;

        db.IdempotencyKeys.Add(new IdempotencyKey
        {
            Key = command.IdempotencyKey,
            CustomerId = command.CustomerId,
            OrderId = orderId,
            CreatedAt = now,
        });

        await messaging.PublishAsync(new CheckoutRequested(
            orderId,
            cart.Id,
            command.CustomerId,
            lines,
            cart.DiscountCode,
            subtotal,
            discount,
            total,
            cart.Items[0].Currency)).ConfigureAwait(false);

        return CheckoutResult.Success(orderId);
    }
}
