namespace Shop.BuildingBlocks.Modules;

/// <summary>
/// Applies one module's database migrations. A module registers its implementation when it has a
/// <c>DbContext</c>; <c>dotnet run --project src/Shop.Core -- migrate</c> runs every registration
/// (CONVENTIONS section 6), so a new module is migrated by adding it, not by editing the command.
/// </summary>
public interface IModuleMigrations
{
    /// <summary>Applies the pending migrations of this module. Must be idempotent.</summary>
    /// <param name="cancellationToken">Cancels the migration.</param>
    Task ApplyAsync(CancellationToken cancellationToken);
}
