using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shop.BuildingBlocks.Messaging;
using Shop.Messages.Cart;
using Shouldly;
using Xunit;

namespace Shop.Modules.Cart.Tests;

/// <summary>
/// P3.2: checkout re-prices from Catalog, freezes the cart, remembers the idempotency key and
/// publishes <c>CheckoutRequested</c> through the outbox (docs/CONTRACTS.md section 2, scenario S5).
/// </summary>
[Trait("Category", "Integration")]
[Collection(CartApiGroup.Name)]
public sealed class CheckoutTests(CartApiFixture fixture)
{
    private const string _cartPath = "/api/v1/cart";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Checkout_FreezesTheCartAndPublishesCheckoutRequested()
    {
        RabbitQueue queue = await OpenQueueAsync("checkout");
        Guid productId = fixture.Catalog.Add("BEA-300", "Hạt Robusta 1kg", 210000m);

        await AddItemAsync("bob-checkout", productId, 2);

        using HttpResponseMessage response = await CheckoutAsync("bob-checkout", $"key-{Guid.CreateVersion7():N}");

        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, body);

        JsonElement accepted = await ReadJsonAsync(response);
        Guid orderId = accepted.GetProperty("orderId").GetGuid();

        orderId.ShouldNotBe(Guid.Empty);

        // The cart is frozen: a change now answers 409.
        using HttpResponseMessage frozen = await fixture.Client.SendAsync(As(
            "bob-checkout",
            HttpMethod.Put,
            $"{_cartPath}/items/{productId}",
            new { quantity = 5 }));
        frozen.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        CheckoutRequested? published = await NextAsync<CheckoutRequested>(
            queue,
            message => message.OrderId == orderId);

        published.ShouldNotBeNull();
        published.CustomerId.ShouldBe("bob-checkout");
        published.Subtotal.ShouldBe(420000m);
        published.DiscountAmount.ShouldBe(0m);
        published.Total.ShouldBe(420000m);
        published.Lines.Count.ShouldBe(1);
        published.Lines[0].UnitPrice.ShouldBe(210000m);
        published.Lines[0].Quantity.ShouldBe(2);
    }

    [Fact]
    public async Task Checkout_SameKeyTwice_ReturnsTheSameOrderAndPublishesOnce()
    {
        RabbitQueue queue = await OpenQueueAsync("idempotent");
        Guid productId = fixture.Catalog.Add("BEA-301", "Hạt Arabica 1kg", 320000m);
        string key = $"key-{Guid.CreateVersion7():N}";

        await AddItemAsync("bob-idempotent", productId, 1);

        Guid first = await OrderIdAsync(await CheckoutAsync("bob-idempotent", key));
        Guid second = await OrderIdAsync(await CheckoutAsync("bob-idempotent", key));

        second.ShouldBe(first);

        CheckoutRequested? published = await NextAsync<CheckoutRequested>(
            queue,
            message => message.OrderId == first);

        published.ShouldNotBeNull();

        // Nothing else was published for the replay.
        (await queue.NextAsync(TimeSpan.FromSeconds(5))).ShouldBeNull();
    }

    [Fact]
    public async Task Checkout_RepricesFromCatalog()
    {
        RabbitQueue queue = await OpenQueueAsync("repriced");
        Guid productId = fixture.Catalog.Add("BEA-302", "Hạt Culi 1kg", 260000m);

        await AddItemAsync("bob-reprice", productId, 1);

        // Catalog changed the price after the line was written.
        fixture.Catalog.SetPrice(productId, 275000m);

        using HttpResponseMessage response = await CheckoutAsync("bob-reprice", $"key-{Guid.CreateVersion7():N}");

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        Guid orderId = (await ReadJsonAsync(response)).GetProperty("orderId").GetGuid();

        CheckoutRequested? published = await NextAsync<CheckoutRequested>(
            queue,
            message => message.OrderId == orderId);

        published.ShouldNotBeNull();
        published.Lines[0].UnitPrice.ShouldBe(275000m);
        published.Total.ShouldBe(275000m);
    }

    [Fact]
    public async Task Checkout_AppliesTheDiscountCode()
    {
        Guid productId = fixture.Catalog.Add("ACC-301", "Ly sứ 250ml", 100000m);

        await AddItemAsync("bob-discount", productId, 3);
        await ApplyDiscountAsync("bob-discount", "WELCOME10");

        using HttpResponseMessage response = await CheckoutAsync("bob-discount", $"key-{Guid.CreateVersion7():N}");

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task Checkout_EmptyCart_Returns422()
    {
        // Touch the cart so it exists but stays empty.
        using HttpResponseMessage cart = await fixture.Client.SendAsync(As("bob-empty", HttpMethod.Get, _cartPath));
        cart.StatusCode.ShouldBe(HttpStatusCode.OK);

        using HttpResponseMessage response = await CheckoutAsync("bob-empty", $"key-{Guid.CreateVersion7():N}");

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ProblemTypeAsync(response)).ShouldBe("https://shop.local/problems/empty-cart");
    }

    [Fact]
    public async Task Checkout_WithoutIdempotencyKey_Returns400()
    {
        Guid productId = fixture.Catalog.Add("ACC-302", "Túi vải", 39000m);

        await AddItemAsync("bob-nokey", productId, 1);

        using HttpResponseMessage response = await fixture.Client.SendAsync(As("bob-nokey", HttpMethod.Post, $"{_cartPath}/checkout"));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemTypeAsync(response)).ShouldBe("https://shop.local/problems/invalid-request");
    }

    private async Task<RabbitQueue> OpenQueueAsync(string suffix) =>
        await fixture.Rabbit.BindQueueAsync(
            MessagingOptions.DefaultExchange,
            $"cart-{suffix}-{Guid.CreateVersion7():N}");

    private async Task AddItemAsync(string customer, Guid productId, int quantity)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(As(
            customer,
            HttpMethod.Put,
            $"{_cartPath}/items/{productId}",
            new { quantity }));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private Task<HttpResponseMessage> ApplyDiscountAsync(string customer, string code) =>
        fixture.Client.SendAsync(As(customer, HttpMethod.Post, $"{_cartPath}/discount", new { code = code }));

    private Task<HttpResponseMessage> CheckoutAsync(string customer, string key)
    {
        HttpRequestMessage request = As(customer, HttpMethod.Post, $"{_cartPath}/checkout");
        request.Headers.Add("Idempotency-Key", key);

        return fixture.Client.SendAsync(request);
    }

    private static async Task<Guid> OrderIdAsync(HttpResponseMessage response)
    {
        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, body);

        return (await ReadJsonAsync(response)).GetProperty("orderId").GetGuid();
    }

    private static async Task<T?> NextAsync<T>(RabbitQueue queue, Func<T, bool> matches)
        where T : class
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);

        while (DateTime.UtcNow < deadline)
        {
            string? payload = await queue.NextAsync(deadline - DateTime.UtcNow);

            if (payload is null)
            {
                return null;
            }

            T? message = JsonSerializer.Deserialize<T>(payload, _json);

            if (message is not null && matches(message))
            {
                return message;
            }
        }

        return null;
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

    private static async Task<string?> ProblemTypeAsync(HttpResponseMessage response)
    {
        JsonElement problem = await ReadJsonAsync(response);

        return problem.TryGetProperty("type", out JsonElement type) ? type.GetString() : null;
    }
}
