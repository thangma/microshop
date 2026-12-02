using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Shop.Bff.Tests;

/// <summary>
/// P5.1: the Mobile BFF answers the same data in the trimmed shape of docs/CONTRACTS.md - no sku, no
/// description, no category - and degrades the same way when Recommendation is down.
/// </summary>
[Trait("Category", "Integration")]
[Collection(MobileBffGroup.Name)]
public sealed class MobileBffTests(MobileBffFixture fixture) : IAsyncLifetime
{
    private const string _products = """
        {"items":[
          {"id":"0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01","sku":"BEAN-1","name":"Arabica","description":"long",
           "category":"Beans","price":120000,"currency":"VND","onHand":10}],
         "total":1,"page":1,"pageSize":8}
        """;

    /// <inheritdoc />
    public Task InitializeAsync()
    {
        fixture.Reset();

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Home_TrimsTheProductsToIdNamePriceAndCurrency()
    {
        fixture.Core.Returns("/api/v1/catalog/products", _products);

        using HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Get, "/bff/mobile/home", role: null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement home = await BffFixture.ReadAsync(response);

        home.GetProperty("featured").GetArrayLength().ShouldBe(1);

        JsonElement product = home.GetProperty("featured")[0];

        product.GetProperty("name").GetString().ShouldBe("Arabica");
        product.GetProperty("price").GetDecimal().ShouldBe(120000m);
        product.GetProperty("currency").GetString().ShouldBe("VND");
        product.TryGetProperty("sku", out _).ShouldBeFalse();
        product.TryGetProperty("description", out _).ShouldBeFalse();
        product.TryGetProperty("category", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Product_WhenRecommendationIsDown_StillAnswersTheTrimmedProduct()
    {
        fixture.Core.Returns("/api/v1/catalog/products/0193f2a0", """
            {"id":"0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01","sku":"BEAN-1","name":"Arabica","category":"Beans",
             "price":120000,"currency":"VND","onHand":10}
            """);
        fixture.Recommendation.Throws("/api/v1/recommendations/products/0193f2a0");

        using HttpResponseMessage response = await fixture.SendAsync(
            HttpMethod.Get,
            "/bff/mobile/products/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01",
            role: null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement page = await BffFixture.ReadAsync(response);

        page.GetProperty("product").GetProperty("name").GetString().ShouldBe("Arabica");
        page.GetProperty("recommendations").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Cart_ForwardsTheTokenAndThePathToCore()
    {
        fixture.Core.Returns("/api/v1/cart", """{"customerId":"alice","status":"Open","items":[]}""");

        using HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Get, "/bff/mobile/cart");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        RecordedRequest forwarded = fixture.Core.RequestsTo("/api/v1/cart")[^1];

        forwarded.Path.ShouldBe("/api/v1/cart");
        forwarded.Authorization.ShouldBe("Bearer test-token");
    }

    [Fact]
    public async Task Checkout_WithoutAToken_IsRejected()
    {
        using HttpResponseMessage response = await fixture.SendAsync(
            HttpMethod.Post,
            "/bff/mobile/cart/checkout",
            "{}",
            role: null);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Order_ForwardsThePathToCore()
    {
        fixture.Core.Returns("/api/v1/orders/0193f2a0", """{"orderId":"0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01","status":"Confirmed"}""");

        using HttpResponseMessage response = await fixture.SendAsync(
            HttpMethod.Get,
            "/bff/mobile/orders/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await BffFixture.ReadAsync(response)).GetProperty("status").GetString().ShouldBe("Confirmed");
        fixture.Core.RequestsTo("/api/v1/orders")[^1].Path
            .ShouldBe("/api/v1/orders/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01");
    }
}
