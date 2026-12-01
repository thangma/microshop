using Microsoft.EntityFrameworkCore;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Cart.Data;

namespace Shop.Modules.Cart;

/// <summary>
/// Applies the Cart migrations. Registered as <see cref="IModuleMigrations"/>, so
/// <c>dotnet run --project src/Shop.Core -- migrate</c> runs it without knowing about Cart.
/// </summary>
internal sealed class CartMigrations(CartDbContext db) : IModuleMigrations
{
    // Identifiers cannot be parameterized, and EF would turn an interpolated string into a parameter
    // ("create schema if not exists $1"), so the statement is a literal that must match
    // CartDbContext.Schema.
    private const string _ensureSchemaSql = "create schema if not exists cart";

    /// <inheritdoc />
    public async Task ApplyAsync(CancellationToken cancellationToken)
    {
        // EF writes its migrations history table before running anything else, so the schema has to
        // exist first; the migration itself also ensures it, which keeps this idempotent.
        await db.Database.ExecuteSqlRawAsync(_ensureSchemaSql, cancellationToken).ConfigureAwait(false);

        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }
}
