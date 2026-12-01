using Shop.Modules.Cart.Data;

namespace Shop.Modules.Cart.Domain;

/// <summary>One line as the total is computed: a unit price and a quantity.</summary>
/// <param name="UnitPrice">Price per unit.</param>
/// <param name="Quantity">Units on the line.</param>
internal sealed record PricedLine(decimal UnitPrice, int Quantity);

/// <summary>
/// The cart arithmetic, kept away from the endpoints so it can be tested without a database:
/// subtotal, discount amount and total (docs/CONTRACTS.md section 2, docs/ARCHITECTURE.md section 4).
/// </summary>
internal static class CartPricing
{
    /// <summary>Sums the lines.</summary>
    /// <param name="lines">The priced lines.</param>
    /// <returns>The subtotal, never negative.</returns>
    internal static decimal Subtotal(IEnumerable<PricedLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        return lines.Sum(line => line.UnitPrice * line.Quantity);
    }

    /// <summary>
    /// Applies a discount rule to a subtotal. A subtotal below the rule's minimum earns nothing, and
    /// no discount can take the cart below zero.
    /// </summary>
    /// <param name="kind">Percent or fixed amount.</param>
    /// <param name="value">Percentage (for example <c>10</c>) or amount in the cart currency.</param>
    /// <param name="minSubtotal">Subtotal the rule requires before it applies.</param>
    /// <param name="subtotal">Current subtotal.</param>
    /// <returns>The amount to take off, between zero and <paramref name="subtotal"/>.</returns>
    internal static decimal Discount(DiscountKind kind, decimal value, decimal minSubtotal, decimal subtotal)
    {
        if (subtotal <= 0m || subtotal < minSubtotal || value <= 0m)
        {
            return 0m;
        }

        decimal amount = kind switch
        {
            DiscountKind.Percent => Math.Round(subtotal * value / 100m, 2, MidpointRounding.AwayFromZero),
            DiscountKind.FixedAmount => value,
            _ => 0m,
        };

        return Math.Min(amount, subtotal);
    }

    /// <summary>Subtotal minus discount.</summary>
    /// <param name="subtotal">The subtotal.</param>
    /// <param name="discount">The discount amount.</param>
    /// <returns>What the customer pays.</returns>
    internal static decimal Total(decimal subtotal, decimal discount) => subtotal - discount;
}
