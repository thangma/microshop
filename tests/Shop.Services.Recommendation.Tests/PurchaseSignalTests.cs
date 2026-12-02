using Shop.Messages.Catalog;
using Shop.Messages.Ordering;
using Shop.Services.Recommendation.Contracts;
using Shouldly;
using Xunit;

namespace Shop.Services.Recommendation.Tests;

/// <summary>
/// P6.2: <c>OrderConfirmed</c> teaches the service what sold. The counters are read straight from
/// <c>reco.product_purchases</c>, because the effect on the ranking is a tie-break, not a number the
/// endpoint reports separately.
/// </summary>
[Collection(RecommendationApiGroup.Name)]
public sealed class PurchaseSignalTests : IAsyncLifetime
{
    private readonly RecommendationApiFixture _fixture;

    public PurchaseSignalTests(RecommendationApiFixture fixture) => _fixture = fixture;

    /// <summary>One host for the whole collection, so each fact starts from empty tables.</summary>
    /// <returns>A task that completes when the tables are empty.</returns>
    public Task InitializeAsync() => _fixture.ResetAsync();

    /// <inheritdoc />
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task S8_A_confirmed_order_counts_its_units()
    {
        var productId = Guid.NewGuid();

        await _fixture.PublishAsync(new OrderConfirmed(
            Guid.NewGuid(),
            "customer-1",
            [new OrderedLine(productId, 2), new OrderedLine(Guid.NewGuid(), 1)]));

        object? units = await _fixture.WaitForScalarAsync(
            "SELECT units FROM reco.product_purchases WHERE product_id = @product_id",
            productId,
            2);

        units.ShouldBe(2);

        object? orders = await _fixture.WaitForScalarAsync(
            "SELECT orders FROM reco.product_purchases WHERE product_id = @product_id",
            productId,
            1);

        orders.ShouldBe(1);
    }

    [Fact]
    public async Task S8_Two_orders_accumulate()
    {
        var productId = Guid.NewGuid();

        await _fixture.PublishAsync(new OrderConfirmed(Guid.NewGuid(), "customer-2", [new OrderedLine(productId, 1)]));
        await _fixture.PublishAsync(new OrderConfirmed(Guid.NewGuid(), "customer-3", [new OrderedLine(productId, 3)]));

        await _fixture.WaitForScalarAsync(
            "SELECT units FROM reco.product_purchases WHERE product_id = @product_id",
            productId,
            4);

        await _fixture.WaitForScalarAsync(
            "SELECT orders FROM reco.product_purchases WHERE product_id = @product_id",
            productId,
            2);
    }

    [Fact]
    public async Task S8_A_purchase_breaks_a_tie_between_equal_neighbours()
    {
        // Two products with the same text are equally similar to the anchor; the one that sold must
        // come first. The anchor shares their words so both are its candidates.
        var anchorId = Guid.NewGuid();
        var quietId = Guid.NewGuid();
        var popularId = Guid.NewGuid();
        const string _text = "Recycled notebook A5, dotted pages";

        await _fixture.PublishAsync(Product(anchorId, "Recycled notebook A5 with dotted pages", "Input"));
        await _fixture.PublishAsync(Product(quietId, _text, "Stationery"));
        await _fixture.PublishAsync(Product(popularId, _text, "Stationery"));

        await _fixture.WaitAsync(anchorId, body => body.Items.Count == 2, [quietId, popularId]);

        await _fixture.PublishAsync(new OrderConfirmed(Guid.NewGuid(), "customer-4", [new OrderedLine(popularId, 5)]));

        await _fixture.WaitForScalarAsync(
            "SELECT units FROM reco.product_purchases WHERE product_id = @product_id",
            popularId,
            5);

        RecommendationResponse answer = await _fixture.WaitAsync(
            anchorId,
            body => body.Items.Count == 2 && body.Items[0].ProductId == popularId,
            [popularId]);

        answer.Items[0].ProductId.ShouldBe(popularId);
        answer.Items[0].Units.ShouldBe(5);
        answer.Items[1].Units.ShouldBe(0);
    }

    private static ProductUpserted Product(Guid productId, string name, string category) =>
        new(productId, $"SKU-{productId:N}", name, name, category, 4.5m, "EUR", 1);
}
