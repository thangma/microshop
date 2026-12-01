using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Shop.Bff.Tests;

/// <summary>
/// P5.1: the Web BFF aggregates the home page and the product page, degrades when Recommendation is
/// down, and passes the cart and order calls through to Core unchanged - including the token and the
/// idempotency key, without which Core would answer as an anonymous client.
/// </summary>
[Trait("Category", "Integration")]
[Collection(WebBffGroup.Name)]
public sealed class WebBffTests(WebBffFixture fixture) : IAsyncLifetime
{
    /// <inheritdoc />
    public Task InitializeAsync()
    {
        fixture.Reset();

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DisposeAsync() => Task.CompletedTask;

    private const string _products = """
        {"items":[
          {"id":"0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01","sku":"BEAN-1","name":"Arabica","category":"Beans",
           "price":120000,"currency":"VND","onHand":10},
          {"id":"0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e02","sku":"EQUIP-1","name":"Grinder","category":"Equipment",
           "price":900000,"currency":"VND","onHand":3}],
         "total":2,"page":1,"pageSize":12}
        """;

    private const string _product = """
        {"id":"0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01","sku":"BEAN-1","name":"Arabica","description":"d",
         "category":"Beans","price":120000,"currency":"VND","version":1,"onHand":10}
        """;

    [Fact]
    public async Task Home_AggregatesTheFeaturedProductsAndTheCategories()
    {
        fixture.Core.Returns("/api/v1/catalog/products", _products);

        using HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Get, "/bff/web/home", role: null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement home = await BffFixture.ReadAsync(response);

        home.GetProperty("featured").GetArrayLength().ShouldBe(2);
        home.GetProperty("featured")[0].GetProperty("productId").GetGuid()
            .ShouldBe(Guid.Parse("0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01"));
        home.GetProperty("featured")[0].GetProperty("name").GetString().ShouldBe("Arabica");
        string.Join(',', home.GetProperty("categories").EnumerateArray().Select(category => category.GetString()))
            .ShouldBe("Beans,Equipment");
    }

    [Fact]
    public async Task Product_WithRecommendations_ReturnsThemNextToTheProduct()
    {
        fixture.Core.Returns("/api/v1/catalog/products/0193f2a0", _product);
        fixture.Recommendation.Returns("/api/v1/recommendations/products/0193f2a0", """
            {"items":[{"productId":"0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e02","name":"Grinder","price":900000,"currency":"VND"}]}
            """);

        using HttpResponseMessage response = await fixture.SendAsync(
            HttpMethod.Get,
            "/bff/web/products/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01",
            role: null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement page = await BffFixture.ReadAsync(response);

        page.GetProperty("product").GetProperty("name").GetString().ShouldBe("Arabica");
        page.GetProperty("recommendations").GetArrayLength().ShouldBe(1);
        page.GetProperty("recommendations")[0].GetProperty("name").GetString().ShouldBe("Grinder");
    }

    [Fact]
    public async Task Product_WhenRecommendationIsDown_KeepsTheProductAndAnswersAnEmptyList()
    {
        fixture.Core.Returns("/api/v1/catalog/products/0193f2a0", _product);
        fixture.Recommendation.Throws("/api/v1/recommendations/products/0193f2a0");

        using HttpResponseMessage response = await fixture.SendAsync(
            HttpMethod.Get,
            "/bff/web/products/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01",
            role: null);

        // The degradation of docs/CONTRACTS.md: a product page without neighbours, not an error.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement page = await BffFixture.ReadAsync(response);

        page.GetProperty("product").GetProperty("name").GetString().ShouldBe("Arabica");
        page.GetProperty("recommendations").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Product_ForAnUnknownProduct_Answers404ProblemDetails()
    {
        fixture.Core.Returns(
            "/api/v1/catalog/products/0193f2a0",
            """{"type":"https://shop.local/problems/product-not-found","title":"No product","status":404}""",
            HttpStatusCode.NotFound);

        using HttpResponseMessage response = await fixture.SendAsync(
            HttpMethod.Get,
            "/bff/web/products/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e09",
            role: null);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        JsonElement problem = await BffFixture.ReadAsync(response);

        problem.GetProperty("type").GetString().ShouldBe("https://shop.local/problems/product-not-found");
    }

    [Fact]
    public async Task Product_WhenCoreIsDown_Answers503ProblemDetails()
    {
        fixture.Core.Throws("/api/v1/catalog/products/0193f2a0");

        using HttpResponseMessage response = await fixture.SendAsync(
            HttpMethod.Get,
            "/bff/web/products/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e09",
            role: null);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);

        JsonElement problem = await BffFixture.ReadAsync(response);

        problem.GetProperty("type").GetString().ShouldBe("https://shop.local/problems/downstream-unavailable");
    }

    [Fact]
    public async Task Cart_WithoutAToken_IsRejected()
    {
        using HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Get, "/bff/web/cart", role: null);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Cart_ForwardsTheTokenAndThePathToCore()
    {
        fixture.Core.Returns("/api/v1/cart", """{"customerId":"alice","status":"Open","items":[]}""");

        using HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Get, "/bff/web/cart");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await BffFixture.ReadAsync(response)).GetProperty("status").GetString().ShouldBe("Open");

        RecordedRequest forwarded = fixture.Core.RequestsTo("/api/v1/cart")[^1];

        forwarded.Method.ShouldBe("GET");
        forwarded.Path.ShouldBe("/api/v1/cart");
        forwarded.Authorization.ShouldBe("Bearer test-token");
    }

    [Fact]
    public async Task Checkout_ForwardsTheIdempotencyKeyAndAnswersTheAcceptedOrderId()
    {
        fixture.Core.Returns("/api/v1/cart/checkout", """{"orderId":"0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01"}""",
            HttpStatusCode.Accepted);

        using HttpResponseMessage response = await fixture.SendAsync(
            HttpMethod.Post,
            "/bff/web/cart/checkout",
            "{}",
            idempotencyKey: "key-1");

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await BffFixture.ReadAsync(response)).GetProperty("orderId").GetGuid()
            .ShouldBe(Guid.Parse("0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01"));

        RecordedRequest forwarded = fixture.Core.RequestsTo("/api/v1/cart/checkout")[^1];

        forwarded.Method.ShouldBe("POST");
        forwarded.IdempotencyKey.ShouldBe("key-1");
        forwarded.Authorization.ShouldBe("Bearer test-token");
    }

    [Fact]
    public async Task Orders_ForwardTheQueryStringToCore()
    {
        fixture.Core.Returns("/api/v1/orders", """{"items":[],"total":0}""");

        using HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Get, "/bff/web/orders?page=2&pageSize=5");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        fixture.Core.RequestsTo("/api/v1/orders")[^1].Path.ShouldBe("/api/v1/orders?page=2&pageSize=5");
    }

    [Fact]
    public async Task Search_IsForwardedToTheSearchService()
    {
        fixture.Search.Returns("/api/v1/search/products", """{"items":[],"total":0}""");

        using HttpResponseMessage response = await fixture.SendAsync(
            HttpMethod.Get,
            "/bff/web/search?q=grinder",
            role: null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        fixture.Search.RequestsTo("/api/v1/search/products")[^1].Path
            .ShouldBe("/api/v1/search/products?q=grinder");
    }

    [Fact]
    public async Task CartItem_PutForwardsTheBody()
    {
        fixture.Core.Returns("/api/v1/cart/items/0193f2a0", """{"items":[{"productId":"0193f2a0","quantity":2}]}""");

        using HttpResponseMessage response = await fixture.SendAsync(
            HttpMethod.Put,
            "/bff/web/cart/items/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01",
            """{"quantity":2}""");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        RecordedRequest forwarded = fixture.Core.RequestsTo("/api/v1/cart/items")[^1];

        forwarded.Method.ShouldBe("PUT");
        forwarded.Path.ShouldBe("/api/v1/cart/items/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e01");
        forwarded.Json().GetProperty("quantity").GetInt32().ShouldBe(2);
    }
}
