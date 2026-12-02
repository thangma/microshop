using System.Net;
using System.Text.Json;
using Shop.Messages.Catalog;
using Shop.Services.Recommendation.Contracts;
using Shouldly;
using Xunit;

namespace Shop.Services.Recommendation.Tests;

/// <summary>
/// P6.2: a product event becomes a vector, and the similarity endpoint answers its nearest neighbours.
/// The vectors come from the deterministic fake provider, so the expectations are arithmetic, not a
/// judgement about a model (docs/QUESTIONS.md Q25).
/// </summary>
[Collection(RecommendationApiGroup.Name)]
public sealed class RecommendationQueryTests : IAsyncLifetime
{
    private readonly RecommendationApiFixture _fixture;

    public RecommendationQueryTests(RecommendationApiFixture fixture) => _fixture = fixture;

    /// <summary>One host for the whole collection, so each fact starts from empty tables.</summary>
    /// <returns>A task that completes when the tables are empty.</returns>
    public Task InitializeAsync() => _fixture.ResetAsync();

    /// <inheritdoc />
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task S8_A_published_product_is_recommended_to_its_neighbours()
    {
        var keyboardId = Guid.NewGuid();
        var keysId = Guid.NewGuid();
        var gardenId = Guid.NewGuid();

        await _fixture.PublishAsync(Product(keyboardId, "Mechanical keyboard with brown switches", "A keyboard for people who type a lot", "Input", 1));
        await _fixture.PublishAsync(Product(keysId, "Mechanical keyboard keycaps", "Replacement keycaps for a mechanical keyboard", "Input", 1));
        await _fixture.PublishAsync(Product(gardenId, "Garden watering can", "Ten litre watering can for the garden", "Garden", 1));

        // All three words of the first two products overlap, so the keycaps must come first and the
        // watering can - which shares no word at all - last.
        RecommendationResponse answer = await _fixture.WaitAsync(
            keyboardId,
            body => body.Items.Count == 2,
            [keysId, gardenId]);

        answer.Items[0].ProductId.ShouldBe(keysId);
        answer.Items[0].Name.ShouldBe("Mechanical keyboard keycaps");
        answer.Items[0].Category.ShouldBe("Input");
        answer.Items[0].Sku.ShouldBe($"SKU-{keysId:N}");
        answer.Items[0].Price.ShouldBe(9.99m);
        answer.Items[0].Currency.ShouldBe("EUR");
        answer.Items[0].Score.ShouldBeInRange(0.5, 1.0);
        answer.Items.ShouldNotContain(item => item.ProductId == keyboardId);
        answer.Items[^1].ProductId.ShouldBe(gardenId);
    }

    [Fact]
    public async Task S8_Two_products_with_the_same_text_are_the_same_vector()
    {
        var originalId = Guid.NewGuid();
        var copyId = Guid.NewGuid();
        const string _text = "Ceramic coffee mug, four hundred millilitres";

        await _fixture.PublishAsync(Product(originalId, _text, "A mug for coffee", "Kitchen", 1));
        await _fixture.PublishAsync(Product(copyId, _text, "A mug for coffee", "Kitchen", 1));

        RecommendationResponse answer = await _fixture.WaitAsync(originalId, body => body.Items.Count == 1);

        answer.Items[0].ProductId.ShouldBe(copyId);

        // The same text yields the same unit vector, and cosine similarity of identical vectors is 1.
        answer.Items[0].Score.ShouldBe(1.0, 1e-6);
    }

    [Fact]
    public async Task S8_A_stale_version_never_overwrites_a_newer_one()
    {
        var productId = Guid.NewGuid();
        var witnessId = Guid.NewGuid();
        var markerId = Guid.NewGuid();

        await _fixture.PublishAsync(Product(productId, "Travel backpack twenty litres", "A backpack for a short trip", "Travel", 5));
        await _fixture.PublishAsync(Product(witnessId, "Travel backpack rain cover", "A rain cover for a travel backpack", "Travel", 1));

        RecommendationResponse before = await _fixture.WaitAsync(
            witnessId,
            body => body.Items.Any(item => item.ProductId == productId),
            [productId]);

        before.Items.Single(item => item.ProductId == productId).Name.ShouldBe("Travel backpack twenty litres");

        // An event that arrives late still carries an older version: it must be ignored, not applied.
        // The marker is published after it on the same queue, so once the marker is stored the older
        // version has been handled - Wolverine takes one message at a time per queue.
        await _fixture.PublishAsync(Product(productId, "Travel rucksack twenty litres", "A backpack for a short trip", "Travel", 3));
        await _fixture.PublishAsync(Product(markerId, "Travel backpack packing cubes", "Packing cubes for a travel backpack", "Travel", 1));

        RecommendationResponse after = await _fixture.WaitAsync(
            witnessId,
            body => body.Items.Any(item => item.ProductId == markerId),
            [markerId]);

        after.Items.Single(item => item.ProductId == productId).Name.ShouldBe("Travel backpack twenty litres");
    }

    [Fact]
    public async Task S8_A_deleted_product_stops_being_recommended()
    {
        var staysId = Guid.NewGuid();
        var goesId = Guid.NewGuid();

        await _fixture.PublishAsync(Product(staysId, "Standing desk oak", "An oak standing desk", "Office", 1));
        await _fixture.PublishAsync(Product(goesId, "Standing desk walnut", "A walnut standing desk", "Office", 1));

        await _fixture.WaitAsync(staysId, body => body.Items.Count == 1, [goesId]);

        await _fixture.PublishAsync(new ProductDeleted(goesId, 2));

        await _fixture.WaitAsync(
            staysId,
            body => body.Items.Count == 0,
            timeout: TimeSpan.FromSeconds(10));

        (await _fixture.QueryAsync(goesId)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_product_that_was_never_indexed_is_a_404()
    {
        (HttpStatusCode status, RecommendationResponse? body) = await _fixture.QueryAsync(Guid.NewGuid());

        status.ShouldBe(HttpStatusCode.NotFound);
        body.ShouldBeNull();

        using HttpResponseMessage response = await _fixture.Client.GetAsync(
            new Uri($"/api/v1/recommendations/products/{Guid.NewGuid()}", UriKind.Relative));

        using JsonDocument problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

        problem.RootElement.GetProperty("type").GetString()
            .ShouldBe("https://shop.local/problems/product-not-indexed");
    }

    [Fact]
    public async Task The_limit_is_honoured_and_clamped()
    {
        var anchorId = Guid.NewGuid();

        await _fixture.PublishAsync(Product(anchorId, "Wooden pencil set", "Six wooden pencils", "Stationery", 1));

        for (int index = 0; index < 4; index++)
        {
            await _fixture.PublishAsync(Product(
                Guid.NewGuid(),
                $"Wooden pencil number {index}",
                "A wooden pencil",
                "Stationery",
                1));
        }

        await _fixture.WaitAsync(anchorId, body => body.Items.Count == 4);

        (HttpStatusCode status, RecommendationResponse? limited) = await _fixture.QueryAsync(anchorId, limit: 2);

        status.ShouldBe(HttpStatusCode.OK);
        limited!.Items.Count.ShouldBe(2);

        (_, RecommendationResponse? clamped) = await _fixture.QueryAsync(anchorId, limit: 999);

        clamped!.Items.Count.ShouldBe(4);
    }

    private static ProductUpserted Product(Guid productId, string name, string description, string category, int version) =>
        new(productId, $"SKU-{productId:N}", name, description, category, 9.99m, "EUR", version);
}
