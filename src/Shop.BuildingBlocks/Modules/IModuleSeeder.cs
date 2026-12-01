namespace Shop.BuildingBlocks.Modules;

/// <summary>
/// Seeds one module's development data. Run by <c>dotnet run --project src/Shop.Core -- seed</c>;
/// a module registers its implementation only when it owns reference data.
/// </summary>
public interface IModuleSeeder
{
    /// <summary>Writes the seed data. Running it twice must not duplicate rows.</summary>
    /// <param name="cancellationToken">Cancels the seeding.</param>
    Task SeedAsync(CancellationToken cancellationToken);
}
