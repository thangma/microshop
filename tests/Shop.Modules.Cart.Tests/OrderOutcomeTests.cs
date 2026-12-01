using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shop.Messages.Ordering;
using Shop.Modules.Cart.Data;
using Shouldly;
using Xunit;

namespace Shop.Modules.Cart.Tests;

/// <summary>
/// P3.3: the cart reacts to the end of an order and survives a replayed message - delivery is
/// at-least-once, so every handler runs twice in these tests (docs/CONTRACTS.md section 1).
/// </summary>
[Trait("Category", "Integration")]
[Collection(CartApiGroup.Name)]
public sealed class OrderOutcomeTests(CartApiFixture fixture)
{
    private const string _cartPath = "/api/v1/cart";

    [Fact]
    public async Task OrderConfirmed_ClearsTheCartAndReopensIt_AndReplaysAreNoOps()
    {
        Guid productId = fixture.Catalog.Add("BEA-400", "Hạt Decaf 250g", 99000m);

        await AddItemAsync("carol-confirmed", productId, 2);
        await ApplyDiscountAsync("carol-confirmed", "WELCOME10");

        string key = $"key-{Guid.CreateVersion7():N}";
        Guid orderId = await CheckoutAsync("carol-confirmed", key);

        OrderConfirmed confirmed = new(orderId, "carol-confirmed", [new OrderedLine(productId, 2)]);

        await fixture.Bus.InvokeAsync(confirmed);

        JsonElement cart = await CartAsync("carol-confirmed");

        cart.GetProperty("status").GetString().ShouldBe("Open");
        cart.GetProperty("items").GetArrayLength().ShouldBe(0);
        cart.GetProperty("subtotal").GetDecimal().ShouldBe(0m);
        cart.GetProperty("discountCode").ValueKind.ShouldBe(JsonValueKind.Null);

        // Replay the same message: nothing changes and nothing throws.
        await fixture.Bus.InvokeAsync(confirmed);

        JsonElement replayed = await CartAsync("carol-confirmed");

        replayed.GetProperty("status").GetString().ShouldBe("Open");
        replayed.GetProperty("items").GetArrayLength().ShouldBe(0);

        // The idempotency key still answers with the original order, so a late retry is still safe.
        Guid retried = await CheckoutAsync("carol-confirmed", key);

        retried.ShouldBe(orderId);
    }

    [Fact]
    public async Task OrderCancelled_ReopensTheCartKeepsTheLines_AndReplaysAreNoOps()
    {
        Guid productId = fixture.Catalog.Add("BEA-401", "Hạt Blend 500g", 145000m);

        await AddItemAsync("carol-cancelled", productId, 3);

        Guid orderId = await CheckoutAsync("carol-cancelled", $"key-{Guid.CreateVersion7():N}");

        // The freeze is real...
        using (HttpResponseMessage frozen = await PutItemAsync("carol-cancelled", productId, 1))
        {
            frozen.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }

        OrderCancelled cancelled = new(orderId, "carol-cancelled", "PaymentFailed");

        await fixture.Bus.InvokeAsync(cancelled);

        JsonElement cart = await CartAsync("carol-cancelled");

        cart.GetProperty("status").GetString().ShouldBe("Open");
        cart.GetProperty("items").GetArrayLength().ShouldBe(1);
        cart.GetProperty("items")[0].GetProperty("quantity").GetInt32().ShouldBe(3);

        // ...and the customer can change the cart again.
        using (HttpResponseMessage reopened = await PutItemAsync("carol-cancelled", productId, 1))
        {
            reopened.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Replay: an open cart stays exactly as it is.
        await fixture.Bus.InvokeAsync(cancelled);

        JsonElement replayed = await CartAsync("carol-cancelled");

        replayed.GetProperty("status").GetString().ShouldBe("Open");
        replayed.GetProperty("items")[0].GetProperty("quantity").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task OrderOutcome_ForACustomerWithoutACart_IsIgnored()
    {
        // No cart, so there is nothing to clear or reopen; the handler must not throw.
        await fixture.Bus.InvokeAsync(new OrderConfirmed(Guid.CreateVersion7(), "dave-no-cart", []));
        await fixture.Bus.InvokeAsync(new OrderCancelled(Guid.CreateVersion7(), "dave-no-cart", "OutOfStock"));

        using IServiceScope scope = fixture.Services.CreateScope();
        CartDbContext db = scope.ServiceProvider.GetRequiredService<CartDbContext>();

        bool exists = await db.Carts.AnyAsync(cart => cart.CustomerId == "dave-no-cart");

        exists.ShouldBeFalse();
    }

    private async Task AddItemAsync(string customer, Guid productId, int quantity)
    {
        using HttpResponseMessage response = await PutItemAsync(customer, productId, quantity);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private Task<HttpResponseMessage> PutItemAsync(string customer, Guid productId, int quantity) =>
        fixture.Client.SendAsync(As(customer, HttpMethod.Put, $"{_cartPath}/items/{productId}", new { quantity }));

    private Task<HttpResponseMessage> ApplyDiscountAsync(string customer, string code) =>
        fixture.Client.SendAsync(As(customer, HttpMethod.Post, $"{_cartPath}/discount", new { code = code }));

    private async Task<Guid> CheckoutAsync(string customer, string key)
    {
        HttpRequestMessage request = As(customer, HttpMethod.Post, $"{_cartPath}/checkout");
        request.Headers.Add("Idempotency-Key", key);

        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, body);

        return (await ReadJsonAsync(response)).GetProperty("orderId").GetGuid();
    }

    private async Task<JsonElement> CartAsync(string customer)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(As(customer, HttpMethod.Get, _cartPath));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return await ReadJsonAsync(response);
    }

    private static HttpRequestMessage As(string customer, HttpMethod method, string path, object? body = null)
    {
        HttpRequestMessage request = new(method, path);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-Test-Roles", "customer");
        request.Headers.Add("X-Test-Sub", customer);

        return request;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        string json = await response.Content.ReadAsStringAsync();

        using var document = JsonDocument.Parse(json);

        return document.RootElement.Clone();
    }
}
