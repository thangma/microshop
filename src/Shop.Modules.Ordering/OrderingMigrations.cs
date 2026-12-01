using Microsoft.EntityFrameworkCore;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Ordering.Data;

namespace Shop.Modules.Ordering;

/// <summary>Applies the Ordering migrations through the host's <c>migrate</c> command.</summary>
internal sealed class OrderingMigrations(OrderingDbContext db) : IModuleMigrations
{
    // Identifiers cannot be parameterized, so the statement is a literal that must match
    // OrderingDbContext.Schema.
    private const string _ensureSchemaSql = "create schema if not exists ordering";

    /// <inheritdoc />
    public async Task ApplyAsync(CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlRawAsync(_ensureSchemaSql, cancellationToken).ConfigureAwait(false);
        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }
}
