using Microsoft.EntityFrameworkCore;

namespace Shop.Modules.Cart.Data;

/// <summary>Loads and creates carts. One cart row per customer, created on first access (docs/CONTRACTS.md section 2).</summary>
internal static class CartStore
{
    /// <summary>Finds the customer's cart with its lines, or <c>null</c>.</summary>
    /// <param name="db">Cart database.</param>
    /// <param name="customerId">The token <c>sub</c> claim.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The cart, or <c>null</c> when the customer has never opened one.</returns>
    internal static Task<ShoppingCart?> FindAsync(CartDbContext db, string customerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);

        return db.Carts
            .Include(cart => cart.Items)
            .FirstOrDefaultAsync(cartEntity => cartEntity.CustomerId == customerId, cancellationToken);
    }

    /// <summary>Finds the customer's cart, creating an empty one on first access.</summary>
    /// <param name="db">Cart database.</param>
    /// <param name="customerId">The token <c>sub</c> claim.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The cart, tracked by <paramref name="db"/>.</returns>
    internal static async Task<ShoppingCart> GetOrCreateAsync(
        CartDbContext db,
        string customerId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);

        ShoppingCart? existing = await FindAsync(db, customerId, cancellationToken).ConfigureAwait(false);

        if (existing is not null)
        {
            return existing;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;

        var cart = new ShoppingCart
        {
            Id = Guid.CreateVersion7(),
            CustomerId = customerId,
            Status = CartStatus.Open,
            CreatedAt = now,
            UpdatedAt = now,
        };

        db.Carts.Add(cart);

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // Two first requests raced; the unique index on customer_id kept one row, so use it.
            db.Entry(cart).State = EntityState.Detached;

            ShoppingCart? winner = await FindAsync(db, customerId, cancellationToken).ConfigureAwait(false);

            if (winner is null)
            {
                throw;
            }

            return winner;
        }

        return cart;
    }
}
