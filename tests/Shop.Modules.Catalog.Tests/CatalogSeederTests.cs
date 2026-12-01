using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Modules;
using Shop.Messages.Catalog;
using Shop.Modules.Catalog.Data;
using Shop.Modules.Catalog.Seed;
using Shouldly;
using Xunit;

namespace Shop.Modules.Catalog.Tests;

/// <summary>
/// P2.4: <c>seed</c> inserts the 20 products a new environment needs, publishes one
/// <c>ProductUpserted</c> per product, and a second run changes nothing.
/// </summary>
[Trait("Category", "Integration")]
[Collection(CatalogApiGroup.Name)]
public sealed class CatalogSeederTests(CatalogApiFixture fixture)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Seed_Twice_LeavesTwentyProductsAndPublishesOnlyOnce()
    {
        RabbitQueue queue = await fixture.Rabbit.BindQueueAsync(
            MessagingOptions.DefaultExchange,
            $"seed-{Guid.CreateVersion7():N}");

        fixture.Logs.Clear();

        await SeedAsync();

        List<string> payloads = await DrainAsync(queue, CatalogSeedData.Products.Count);

        List<ProductUpserted> messages = [.. payloads
            .Select(payload => JsonSerializer.Deserialize<ProductUpserted>(payload, _json))
            .OfType<ProductUpserted>()];

        messages.Count.ShouldBe(CatalogSeedData.Products.Count);
        messages.Select(message => message.Sku).Distinct().Count().ShouldBe(CatalogSeedData.Products.Count);
        messages.ShouldAllBe(message => message.Version == 1);

        new HashSet<string>(messages.Select(message => message.Sku), StringComparer.Ordinal)
            .SetEquals(CatalogSeedData.Products.Select(product => product.Sku))
            .ShouldBeTrue();

        // Nothing beyond the 20: the first run published exactly one event per product.
        (await queue.NextAsync(TimeSpan.FromSeconds(5))).ShouldBeNull();

        // The second run is a no-op, so it publishes nothing at all.
        await SeedAsync();
        (await queue.NextAsync(TimeSpan.FromSeconds(5))).ShouldBeNull();

        fixture.Logs.Snapshot().ShouldBe(string.Empty, "the host logged an error while seeding");

        using IServiceScope scope = fixture.Services.CreateScope();
        CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();

        List<Product> products = await db.Products
            .Include(product => product.Stock)
            .Where(product => CatalogSeedData.Products.Select(seed => seed.Sku).Contains(product.Sku))
            .ToListAsync();

        products.Count.ShouldBe(CatalogSeedData.Products.Count);
        products.Select(product => product.Sku).Distinct().Count().ShouldBe(CatalogSeedData.Products.Count);
        products.Select(product => product.Category).Distinct().OrderBy(category => category).ShouldBe(
            ["Accessories", "Beans", "Coffee", "Equipment"]);
        products.ShouldAllBe(product => product.Currency == CatalogSeedData.Currency);
        products.ShouldAllBe(product => product.Price > 0m);

        int[] stockLevels = [.. products.Select(product => product.Stock?.OnHand ?? -1)];
        stockLevels.ShouldAllBe(onHand => onHand >= 5 && onHand <= 50);
    }

    private async Task SeedAsync()
    {
        using IServiceScope scope = fixture.Services.CreateScope();

        foreach (IModuleSeeder seeder in scope.ServiceProvider.GetServices<IModuleSeeder>())
        {
            await seeder.SeedAsync(CancellationToken.None);
        }
    }

    private static async Task<List<string>> DrainAsync(RabbitQueue queue, int count)
    {
        List<string> payloads = [];
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);

        while (payloads.Count < count && DateTime.UtcNow < deadline)
        {
            string? payload = await queue.NextAsync(deadline - DateTime.UtcNow);

            if (payload is null)
            {
                break;
            }

            payloads.Add(payload);
        }

        return payloads;
    }
}
