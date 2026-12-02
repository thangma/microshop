using Shop.Messages.Catalog;
using Shop.Services.Search.Contracts;
using Shouldly;
using Xunit;

namespace Shop.Services.Search.Tests;

/// <summary>
/// The fallback of docs/INFRA.md section 8: with <c>Search__Backend=postgres</c> the same events feed a
/// full-text table and the same endpoint answers, so the demo runs without an OpenSearch container.
/// </summary>
[Collection(PostgresSearchGroup.Name)]
public sealed class PostgresSearchTests(PostgresSearchFixture fixture)
{
    private static readonly TimeSpan _budget = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_published_product_is_searchable_through_full_text_search()
    {
        Guid productId = Guid.CreateVersion7();

        await fixture.Bus.PublishAsync(new ProductUpserted(
            productId,
            "SKU-PG-TRIPOD",
            "Carbon Tripod",
            "Travel tripod with ball head",
            "photo",
            3400000m,
            "VND",
            1));

        ProductSearchResponse response = await fixture.WaitForProductAsync(productId, "tripod", _budget);

        ProductSearchItem item = response.Items.First(hit => hit.ProductId == productId);

        item.Name.ShouldBe("Carbon Tripod");
        item.Price.ShouldBe(3400000m);
    }

    [Fact]
    public async Task The_description_is_searchable_too()
    {
        Guid productId = Guid.CreateVersion7();

        await fixture.Bus.PublishAsync(new ProductUpserted(
            productId,
            "SKU-PG-LENS",
            "Prime Lens",
            "Aperture ring and weather sealing",
            "photo",
            12500000m,
            "VND",
            1));

        await fixture.WaitForProductAsync(productId, "sealing", _budget);
    }

    [Fact]
    public async Task An_older_version_is_ignored()
    {
        Guid productId = Guid.CreateVersion7();

        await fixture.Bus.PublishAsync(new ProductUpserted(
            productId, "SKU-PG-BAG", "Camera Bag", "Fits one body", "bags", 800000m, "VND", 4));

        await fixture.WaitForProductAsync(productId, "Camera Bag", _budget);

        await fixture.Bus.PublishAsync(new ProductUpserted(
            productId, "SKU-PG-BAG", "Camera Bag Old", "Fits nothing", "bags", 100000m, "VND", 3));

        await Task.Delay(TimeSpan.FromSeconds(1));

        ProductSearchResponse response = await fixture.QueryAsync("Camera Bag");

        response.Items.Single(hit => hit.ProductId == productId).Name.ShouldBe("Camera Bag");
    }

    [Fact]
    public async Task A_deleted_product_leaves_the_table()
    {
        Guid productId = Guid.CreateVersion7();

        await fixture.Bus.PublishAsync(new ProductUpserted(
            productId, "SKU-PG-STRAP", "Neck Strap", "Leather", "bags", 250000m, "VND", 1));

        await fixture.WaitForProductAsync(productId, "Neck Strap", _budget);

        await fixture.Bus.PublishAsync(new ProductDeleted(productId, 2));

        await fixture.WaitForProductToLeaveAsync(productId, "Neck Strap", _budget);
    }
}
