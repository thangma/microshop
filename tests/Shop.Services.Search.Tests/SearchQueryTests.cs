using Shop.Messages.Catalog;
using Shop.Services.Search.Contracts;
using Shouldly;
using Xunit;

namespace Shop.Services.Search.Tests;

/// <summary>
/// Scenario S8, search part (docs/TESTING.md section 5): a product published on the catalog exchange
/// is answerable by the query endpoint within five seconds, an older version never wins, and a deleted
/// product leaves the index.
/// </summary>
[Collection(OpenSearchSearchGroup.Name)]
public sealed class SearchQueryTests(OpenSearchSearchFixture fixture)
{
    private static readonly TimeSpan _budget = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_published_product_is_searchable_within_five_seconds()
    {
        var productId = Guid.CreateVersion7();

        await fixture.PublishAsync(new ProductUpserted(
            productId,
            "SKU-S8-KEYBOARD",
            "Mechanical Keyboard",
            "Brown switches, compact layout, aluminium frame",
            "peripherals",
            125000m,
            "VND",
            1));

        ProductSearchResponse response = await fixture.WaitForProductAsync(productId, "Keyboard", _budget);

        ProductSearchItem item = response.Items.First(hit => hit.ProductId == productId);

        item.Name.ShouldBe("Mechanical Keyboard");
        item.Sku.ShouldBe("SKU-S8-KEYBOARD");
        item.Price.ShouldBe(125000m);
        item.Currency.ShouldBe("VND");
        response.Total.ShouldBeGreaterThan(0);
    }

    // The queue test below needs the handler to be registered at all: this one asks Wolverine to run
    // it in process, so a registration failure is one test, not a five-second mystery.
    [Fact]
    public async Task The_handler_is_registered_and_indexes_in_process()
    {
        var productId = Guid.CreateVersion7();
        var message = new ProductUpserted(
            productId, "SKU-S8-INVOKE", "Invoked Keyboard", "Called directly", "peripherals", 1000m, "VND", 1);

        await fixture.Bus.InvokeAsync(message);

        ProductSearchResponse response = await fixture.WaitForProductAsync(productId, "Invoked Keyboard", _budget);

        response.Items.ShouldContain(hit => hit.ProductId == productId);
    }

    [Fact]
    public async Task A_newer_version_replaces_the_document()
    {
        var productId = Guid.CreateVersion7();

        await fixture.PublishAsync(new ProductUpserted(
            productId, "SKU-S8-MOUSE", "Wireless Mouse", "Silent clicks", "peripherals", 450000m, "VND", 3));

        await fixture.WaitForProductAsync(productId, "Wireless Mouse", _budget);

        await fixture.PublishAsync(new ProductUpserted(
            productId, "SKU-S8-MOUSE", "Wireless Mouse Pro", "Silent clicks, 8k polling", "peripherals", 590000m, "VND", 4));

        ProductSearchResponse updated = await WaitForNameAsync(productId, "Wireless Mouse", "Wireless Mouse Pro", _budget);

        updated.Items.Single(hit => hit.ProductId == productId).Price.ShouldBe(590000m);
    }

    [Fact]
    public async Task An_older_version_is_ignored()
    {
        var productId = Guid.CreateVersion7();

        await fixture.PublishAsync(new ProductUpserted(
            productId, "SKU-S8-HEADSET", "Studio Headset", "Closed back", "audio", 1200000m, "VND", 7));

        await fixture.WaitForProductAsync(productId, "Studio Headset", _budget);

        // The same product, before the change - a reordered or replayed message.
        await fixture.PublishAsync(new ProductUpserted(
            productId, "SKU-S8-HEADSET", "Studio Headset Mk1", "Closed back", "audio", 900000m, "VND", 6));

        // Nothing may change, so the check is that the newer name is still the one answered.
        await Task.Delay(TimeSpan.FromSeconds(1));

        ProductSearchResponse response = await fixture.QueryAsync("Studio Headset");

        ProductSearchItem item = response.Items.Single(hit => hit.ProductId == productId);

        item.Name.ShouldBe("Studio Headset");
        item.Price.ShouldBe(1200000m);
    }

    [Fact]
    public async Task A_deleted_product_leaves_the_index()
    {
        var productId = Guid.CreateVersion7();

        await fixture.PublishAsync(new ProductUpserted(
            productId, "SKU-S8-WEBCAM", "Streaming Webcam", "1080p, autofocus", "peripherals", 890000m, "VND", 2));

        await fixture.WaitForProductAsync(productId, "Streaming Webcam", _budget);

        await fixture.PublishAsync(new ProductDeleted(productId, 3));

        await fixture.WaitForProductToLeaveAsync(productId, "Streaming Webcam", _budget);
    }

    [Fact]
    public async Task The_category_filter_narrows_the_hits()
    {
        var productId = Guid.CreateVersion7();

        await fixture.PublishAsync(new ProductUpserted(
            productId, "SKU-S8-MONITOR", "Ultrawide Monitor", "34 inch, 144 Hz", "displays", 8900000m, "VND", 1));

        await fixture.WaitForProductAsync(productId, "Ultrawide Monitor", _budget);

        ProductSearchResponse other = await fixture.QueryAsync("Ultrawide Monitor", "peripherals");

        other.Items.ShouldNotContain(hit => hit.ProductId == productId);
    }

    private async Task<ProductSearchResponse> WaitForNameAsync(
        Guid productId,
        string text,
        string name,
        TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow.Add(timeout);
        var last = new ProductSearchResponse([], 0);

        while (DateTime.UtcNow < deadline)
        {
            last = await fixture.QueryAsync(text);

            if (last.Items.Any(hit => hit.ProductId == productId && hit.Name == name))
            {
                return last;
            }

            await Task.Delay(200);
        }

        throw new InvalidOperationException(
            $"product {productId} was not renamed to '{name}' within {timeout.TotalSeconds} s; last: {last.Items.Count} hit(s)");
    }
}
