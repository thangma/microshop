using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shop.Modules.Cart.Data;
using Shouldly;
using Xunit;

namespace Shop.Modules.Cart.Tests;

/// <summary>
/// P3.1: the four cart endpoints of docs/CONTRACTS.md section 2, including the discount boundaries
/// and the freeze while a cart is checking out.
/// </summary>
[Trait("Category", "Integration")]
[Collection(CartApiGroup.Name)]
public sealed class CartEndpointsTests(CartApiFixture fixture)
{
    private const string _cartPath = "/api/v1/cart";

    [Fact]
    public async Task GetCart_FirstAccess_CreatesAnEmptyCart()
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(As("alice-empty", HttpMethod.Get, _cartPath));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement cart = await ReadJsonAsync(response);

        cart.GetProperty("cartId").GetGuid().ShouldNotBe(Guid.Empty);
        cart.GetProperty("status").GetString().ShouldBe("Open");
        cart.GetProperty("items").GetArrayLength().ShouldBe(0);
        cart.GetProperty("subtotal").GetDecimal().ShouldBe(0m);
        cart.GetProperty("total").GetDecimal().ShouldBe(0m);
    }

    [Fact]
    public async Task GetCart_SecondAccess_ReturnsTheSameCart()
    {
        Guid first = await CartIdAsync("alice-same");
        Guid second = await CartIdAsync("alice-same");

        second.ShouldBe(first);
    }

    [Fact]
    public async Task PutItem_AddsTheLineWithTheCatalogPrice()
    {
        Guid productId = fixture.Catalog.Add("COF-100", "Robusta rang đậm", 89000m);

        using HttpResponseMessage response = await PutItemAsync("alice-add", productId, 2);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement cart = await ReadJsonAsync(response);
        JsonElement line = cart.GetProperty("items")[0];

        line.GetProperty("productId").GetGuid().ShouldBe(productId);
        line.GetProperty("unitPrice").GetDecimal().ShouldBe(89000m);
        line.GetProperty("quantity").GetInt32().ShouldBe(2);
        line.GetProperty("lineTotal").GetDecimal().ShouldBe(178000m);
        cart.GetProperty("subtotal").GetDecimal().ShouldBe(178000m);
        cart.GetProperty("itemCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task PutItem_Twice_ReplacesTheQuantity()
    {
        Guid productId = fixture.Catalog.Add("COF-101", "Arabica", 129000m);

        await PutItemAsync("alice-twice", productId, 1);
        using HttpResponseMessage response = await PutItemAsync("alice-twice", productId, 3);

        JsonElement cart = await ReadJsonAsync(response);

        cart.GetProperty("items").GetArrayLength().ShouldBe(1);
        cart.GetProperty("items")[0].GetProperty("quantity").GetInt32().ShouldBe(3);
        cart.GetProperty("subtotal").GetDecimal().ShouldBe(387000m);
    }

    [Fact]
    public async Task PutItem_Zero_RemovesTheLine()
    {
        Guid productId = fixture.Catalog.Add("COF-102", "Bạc xỉu", 39000m);

        await PutItemAsync("alice-zero", productId, 2);
        using HttpResponseMessage response = await PutItemAsync("alice-zero", productId, 0);

        JsonElement cart = await ReadJsonAsync(response);

        cart.GetProperty("items").GetArrayLength().ShouldBe(0);
        cart.GetProperty("subtotal").GetDecimal().ShouldBe(0m);
    }

    [Fact]
    public async Task PutItem_UnknownProduct_Returns404ProblemDetails()
    {
        using HttpResponseMessage response = await PutItemAsync("alice-missing", Guid.CreateVersion7(), 1);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ProblemTypeAsync(response)).ShouldBe("https://shop.local/problems/product-not-found");
    }

    [Fact]
    public async Task PutItem_NegativeQuantity_Returns400ProblemDetails()
    {
        Guid productId = fixture.Catalog.Add("COF-103", "Espresso", 45000m);

        using HttpResponseMessage response = await PutItemAsync("alice-negative", productId, -1);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemTypeAsync(response)).ShouldBe("https://shop.local/problems/invalid-request");
    }

    [Fact]
    public async Task DeleteItem_RemovesTheLineAndStaysIdempotent()
    {
        Guid productId = fixture.Catalog.Add("COF-104", "Cà phê sữa đá", 35000m);

        await PutItemAsync("alice-delete", productId, 1);

        using (HttpResponseMessage first = await fixture.Client.SendAsync(As("alice-delete", HttpMethod.Delete, $"{_cartPath}/items/{productId}")))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using HttpResponseMessage second = await fixture.Client.SendAsync(As("alice-delete", HttpMethod.Delete, $"{_cartPath}/items/{productId}"));
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using HttpResponseMessage cart = await fixture.Client.SendAsync(As("alice-delete", HttpMethod.Get, _cartPath));
        JsonElement body = await ReadJsonAsync(cart);

        body.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task ApplyDiscount_Welcome10_TakesTenPercent()
    {
        Guid productId = fixture.Catalog.Add("COF-105", "Phin nhôm", 100000m);

        await PutItemAsync("alice-welcome", productId, 2);

        using HttpResponseMessage response = await ApplyDiscountAsync("alice-welcome", "WELCOME10");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement cart = await ReadJsonAsync(response);

        cart.GetProperty("discountCode").GetString().ShouldBe("WELCOME10");
        cart.GetProperty("discountAmount").GetDecimal().ShouldBe(20000m);
        cart.GetProperty("total").GetDecimal().ShouldBe(180000m);
    }

    [Theory]
    [InlineData(299999, 0)]
    [InlineData(300000, 50000)]
    public async Task ApplyDiscount_Save50K_AppliesOnlyFromTheThreshold(int price, int expectedDiscount)
    {
        string customer = $"alice-save-{price}";
        Guid productId = fixture.Catalog.Add($"EQP-{price}", "Bình Moka", price);

        await PutItemAsync(customer, productId, 1);

        using HttpResponseMessage response = await ApplyDiscountAsync(customer, "SAVE50K");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement cart = await ReadJsonAsync(response);

        cart.GetProperty("discountAmount").GetDecimal().ShouldBe(expectedDiscount);
        cart.GetProperty("total").GetDecimal().ShouldBe(price - expectedDiscount);
    }

    [Fact]
    public async Task ApplyDiscount_UnknownCode_Returns422ProblemDetails()
    {
        using HttpResponseMessage response = await ApplyDiscountAsync("alice-unknown", "FREESTUFF");

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ProblemTypeAsync(response)).ShouldBe("https://shop.local/problems/invalid-discount");
    }

    [Fact]
    public async Task Cart_WithoutToken_Returns401()
    {
        using HttpResponseMessage response = await fixture.Client.GetAsync(_cartPath);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Cart_WithAdminRoleOnly_Returns403()
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(As("admin-user", HttpMethod.Get, _cartPath, roles: "admin"));

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Cart_WhileCheckingOut_RejectsChangesWith409()
    {
        Guid productId = fixture.Catalog.Add("ACC-200", "Ly sứ", 65000m);

        await PutItemAsync("alice-frozen", productId, 1);
        await MarkCheckingOutAsync("alice-frozen");

        using HttpResponseMessage put = await PutItemAsync("alice-frozen", productId, 5);

        put.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ProblemTypeAsync(put)).ShouldBe("https://shop.local/problems/cart-checking-out");

        using HttpResponseMessage discount = await ApplyDiscountAsync("alice-frozen", "WELCOME10");

        discount.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    private async Task<Guid> CartIdAsync(string customer)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(As(customer, HttpMethod.Get, _cartPath));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement cart = await ReadJsonAsync(response);

        return cart.GetProperty("cartId").GetGuid();
    }

    private Task<HttpResponseMessage> PutItemAsync(string customer, Guid productId, int quantity) =>
        fixture.Client.SendAsync(As(
            customer,
            HttpMethod.Put,
            $"{_cartPath}/items/{productId}",
            new { quantity }));

    private Task<HttpResponseMessage> ApplyDiscountAsync(string customer, string code) =>
        fixture.Client.SendAsync(As(customer, HttpMethod.Post, $"{_cartPath}/discount", new { code }));

    private async Task MarkCheckingOutAsync(string customer)
    {
        using IServiceScope scope = fixture.Services.CreateScope();
        CartDbContext db = scope.ServiceProvider.GetRequiredService<CartDbContext>();

        ShoppingCart? cart = await db.Carts.FirstOrDefaultAsync(entity => entity.CustomerId == customer);

        if (cart is null)
        {
            throw new InvalidOperationException($"no cart for '{customer}'");
        }

        cart.Status = CartStatus.CheckingOut;

        await db.SaveChangesAsync();
    }

    private static HttpRequestMessage As(string customer, HttpMethod method, string path, object? body = null, string roles = "customer")
    {
        HttpRequestMessage request = new(method, path);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-Test-Roles", roles);
        request.Headers.Add("X-Test-Sub", customer);

        return request;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        string json = await response.Content.ReadAsStringAsync();

        using var document = JsonDocument.Parse(json);

        return document.RootElement.Clone();
    }

    private static async Task<string?> ProblemTypeAsync(HttpResponseMessage response)
    {
        JsonElement problem = await ReadJsonAsync(response);

        return problem.TryGetProperty("type", out JsonElement type) ? type.GetString() : null;
    }
}
