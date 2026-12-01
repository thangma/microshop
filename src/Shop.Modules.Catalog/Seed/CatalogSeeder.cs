using Microsoft.Extensions.Logging;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Catalog.Commands;
using Wolverine;

namespace Shop.Modules.Catalog.Seed;

/// <summary>
/// Seeds the development catalogue (docs/CONTRACTS.md section 3). It creates products through the
/// same command the API uses, so each seeded product publishes its <c>ProductUpserted</c> through
/// the transactional outbox, and an existing SKU is left untouched - the second run is a no-op.
/// </summary>
internal sealed partial class CatalogSeeder(IMessageBus bus, ILogger<CatalogSeeder> logger) : IModuleSeeder
{
    /// <inheritdoc />
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        int created = 0;
        int existing = 0;

        foreach (SeedProduct product in CatalogSeedData.Products)
        {
            ProductWriteResult result = await bus
                .InvokeAsync<ProductWriteResult>(
                    new CreateProductCommand(
                        product.Sku,
                        product.Name,
                        product.Description,
                        product.Category,
                        product.Price,
                        CatalogSeedData.Currency,
                        product.OnHand),
                    cancellationToken)
                .ConfigureAwait(false);

            if (result.Product is null)
            {
                existing++;
            }
            else
            {
                created++;
            }
        }

        LogSeeded(logger, created, existing, CatalogSeedData.Products.Count);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "seed: catalog created {Created} product(s), {Existing} already present, {Total} in the seed set")]
    private static partial void LogSeeded(ILogger logger, int created, int existing, int total);
}
