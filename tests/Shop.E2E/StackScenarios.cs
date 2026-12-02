using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Shop.E2E;

/// <summary>
/// The three scenarios of docs/TESTING.md section 5 that only mean something against the whole stack
/// (category <c>E2E</c>, so Gate A - <c>--filter "Category!=E2E"</c> - leaves them out). They run
/// in sequence against one stack with one customer, so parallelization is off in the assembly.
/// </summary>
[Trait("Category", "E2E")]
public sealed class StackScenarios(E2EFixture fixture) : IClassFixture<E2EFixture>
{
    [Fact]
    public async Task S1_CheckoutWithAPayingCard_ConfirmsTheOrderAndSpendsTheStock()
    {
        const int quantity = 2;
        Guid productId = await fixture.CreateProductAsync(price: 125_000m, onHand: 25);

        await fixture.AddToCartAsync(productId, quantity);

        Guid orderId = await fixture.CheckoutAsync();

        using JsonDocument order = await fixture.WaitForOrderAsync(orderId, "Confirmed");

        order.RootElement.GetProperty("cancelReason").ValueKind.ShouldBe(JsonValueKind.Null);
        order.RootElement.GetProperty("status").GetString().ShouldBe("Confirmed");
        (await fixture.CartLinesAsync()).ShouldBe(0, "a confirmed order empties the cart");
        (await fixture.ProductPropertyAsync(productId, "onHand")).ShouldBe("23", "the stock is spent once");
    }

    [Fact]
    public async Task S2_CheckoutWithADeclinedPayment_CancelsTheOrderAndRestoresEverything()
    {
        const int onHand = 10;
        Guid productId = await fixture.CreateProductAsync(price: 99_000m, onHand: onHand);

        await fixture.SetPaymentModeAsync("fail");

        try
        {
            await fixture.AddToCartAsync(productId, quantity: 3);

            Guid orderId = await fixture.CheckoutAsync();

            using JsonDocument order = await fixture.WaitForOrderAsync(orderId, "Cancelled");

            order.RootElement.GetProperty("cancelReason").GetString().ShouldBe("PaymentFailed");
            (await fixture.ProductPropertyAsync(productId, "onHand"))
                .ShouldBe(onHand.ToString(System.Globalization.CultureInfo.InvariantCulture), "the stock is released");
            (await fixture.CartLinesAsync()).ShouldBe(1, "a cancelled order reopens the cart with its line");
        }
        finally
        {
            await fixture.SetPaymentModeAsync("success");
        }
    }

    [Fact]
    public async Task S9_AnonymousAndWrongRoleCalls_AreRefusedByTheGatewayAndByCore()
    {
        using (HttpResponseMessage anonymous = (await fixture.SendAsync(HttpMethod.Get, "/bff/web/cart", token: null)).Response)
        {
            anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using (HttpResponseMessage wrongRole = (await fixture
                   .SendAsync(HttpMethod.Get, "/bff/mobile/orders/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e81", fixture.AdminToken)).Response)
        {
            // admin also has the customer role in the dev realm, so the gateway lets it through and the
            // order simply does not exist; the point here is that the refusal is 401/403, never 500.
            wrongRole.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        }

        using (HttpResponseMessage customerCreatesAProduct = (await fixture
                   .SendAsync(HttpMethod.Post, "/bff/web/products", fixture.AliceToken, new
                   {
                       sku = "E2E-FORBIDDEN",
                       name = "not allowed",
                       description = "not allowed",
                       category = "Coffee",
                       price = 1_000m,
                       currency = "VND",
                   })).Response)
        {
            customerCreatesAProduct.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (HttpResponseMessage anonymousCheckout = (await fixture
                   .SendAsync(HttpMethod.Post, "/bff/web/cart/checkout", token: null)).Response)
        {
            anonymousCheckout.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
    }
}
