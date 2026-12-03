using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shop.Messages.Cart;
using Shop.Messages.Payment;
using Shouldly;
using Xunit;

namespace Shop.Modules.Ordering.Tests;

/// <summary>
/// P4.4: the scenarios of docs/TESTING.md section 5 that need the whole chain - S1 (happy path),
/// S2 (declined payment), S3 (payment timeout and the late authorization), S4 (not enough stock) and
/// S6 (the same checkout delivered twice). Everything runs over the real broker and the real outbox.
/// </summary>
[Trait("Category", "Integration")]
[Collection(OrderFlowGroup.Name)]
public sealed class OrderFlowTests(OrderFlowFixture fixture) : IAsyncLifetime
{
    private const string _productsPath = "/api/v1/catalog/products";
    private const string _cartPath = "/api/v1/cart";
    private const string _ordersPath = "/api/v1/orders";
    private const string _behaviorPath = "/api/v1/payment/mock/behavior";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public async Task InitializeAsync() => await SetBehaviorAsync("success", 0, 0);

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task S1_HappyPath_ConfirmsTheOrderSpendsTheStockAndEmptiesTheCart()
    {
        Guid productId = await CreateProductAsync(onHand: 10, price: 100000m);
        var customer = "alice-s1";

        await AddItemAsync(customer, productId, 2);

        Guid orderId = await CheckoutAsync(customer);

        JsonElement order = await WaitForOrderAsync(customer, orderId, candidate =>
            candidate.GetProperty("status").GetString() != "Pending");

        order.GetProperty("status").GetString().ShouldBe("Confirmed");
        order.GetProperty("total").GetDecimal().ShouldBe(200000m);
        order.GetProperty("lines").GetArrayLength().ShouldBe(1);
        order.GetProperty("lines")[0].GetProperty("quantity").GetInt32().ShouldBe(2);

        (await WaitForOnHandAsync(productId, 8)).GetProperty("onHand").GetInt32().ShouldBe(8);
        (await WaitForCartAsync(customer, candidate => candidate.GetProperty("items").GetArrayLength() == 0))
            .GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task S2_DeclinedPayment_CancelsTheOrderAndGivesTheStockBack()
    {
        await SetBehaviorAsync("fail", 0, 0);
        Guid productId = await CreateProductAsync(onHand: 5, price: 50000m);
        var customer = "alice-s2";

        await AddItemAsync(customer, productId, 1);

        Guid orderId = await CheckoutAsync(customer);

        JsonElement order = await WaitForOrderAsync(customer, orderId, candidate =>
            candidate.GetProperty("status").GetString() == "Cancelled");

        order.GetProperty("cancelReason").GetString().ShouldBe("PaymentFailed");
        (await WaitForOnHandAsync(productId, 5)).GetProperty("onHand").GetInt32().ShouldBe(5);

        JsonElement cart = await WaitForCartAsync(customer, candidate =>
            candidate.GetProperty("status").GetString() == "Open");

        cart.GetProperty("status").GetString().ShouldBe("Open");
        cart.GetProperty("items")[0].GetProperty("quantity").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task S3_PaymentTimeout_CancelsTheOrderAndAVoidsALateAuthorization()
    {
        await SetBehaviorAsync("timeout", 0, 0);
        Guid productId = await CreateProductAsync(onHand: 4, price: 40000m);
        var customer = "alice-s3";

        await AddItemAsync(customer, productId, 3);

        Guid orderId = await CheckoutAsync(customer);

        // The payment mock never answers, so only the saga's own timeout can end the wait (3 s here).
        JsonElement order = await WaitForOrderAsync(customer, orderId, candidate =>
            candidate.GetProperty("status").GetString() == "Cancelled");

        order.GetProperty("cancelReason").GetString().ShouldBe("PaymentTimeout");
        (await WaitForOnHandAsync(productId, 4)).GetProperty("onHand").GetInt32().ShouldBe(4);

        // The authorization that was still in flight arrives after the release - the same charge
        // delivered once the mock answers again. It must be voided, not confirmed, and the customer
        // keeps the 4 units free for another order (docs/TESTING.md S3: "if mode flips").
        await SetBehaviorAsync("success", 0, 0);
        await fixture.Bus.InvokeAsync(new AuthorizePayment(orderId, customer, 120000m, "VND"));

        JsonElement payment = await WaitForAsync(
            $"/api/v1/payment/payments/{orderId}",
            candidate => candidate.GetProperty("state").GetString() == "Voided");

        payment.GetProperty("state").GetString().ShouldBe("Voided");

        await AddItemAsync(customer, productId, 4);

        Guid second = await CheckoutAsync(customer);

        (await WaitForOrderAsync(customer, second, candidate =>
            candidate.GetProperty("status").GetString() != "Pending"))
            .GetProperty("status").GetString().ShouldBe("Confirmed");
    }

    [Fact]
    public async Task S7_TheBrokerGoesDownDuringCheckout_AndTheOutboxStillFinishesTheOrder()
    {
        Guid productId = await CreateProductAsync(onHand: 6, price: 30000m);
        var customer = "alice-s7";

        await AddItemAsync(customer, productId, 2);

        Guid orderId;

        await fixture.RevokeBrokerPermissionsAsync();

        try
        {
            // The checkout commits to the cart database and to the outbox; the broker refuses every
            // publish, so nothing is delivered yet - and the caller still gets its order id.
            orderId = await CheckoutAsync(customer);

            using HttpResponseMessage early = await fixture.Client.SendAsync(
                As(customer, HttpMethod.Get, $"{_ordersPath}/{orderId}"));

            early.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally
        {
            await fixture.RestoreBrokerPermissionsAsync();
        }

        // Revoking the permissions killed the application's channels, consumers included: the listener
        // that reads the `ordering` queue comes back on its own schedule, and until it does a message
        // sits in the queue and the order cannot move - which from the HTTP side is indistinguishable
        // from a message that was never delivered (docs/QUESTIONS.md Q17). Waiting for the consumer
        // asserts the recovery instead of racing it.
        var consumers = await fixture.WaitForConsumersAsync("ordering", TimeSpan.FromSeconds(60));
        consumers.ShouldBeGreaterThan(
            0,
            $"the ordering queue never got a consumer back after the outage; queues: {await fixture.QueuesAsync()}");

        // And the sender restarts on its next attempt rather than on a timer, so one ordinary publish
        // after the restore gives it that attempt - which also proves the application can publish again.
        await CreateProductAsync(onHand: 1, price: 1000m);

        // Nothing was lost: once the broker accepts the application again the outbox drains, the saga
        // runs and the order finishes exactly as it would have without the outage.
        // The wait is done in slices with a publish between them. Each publish is what makes the
        // sender try again, so a sender that came back from its channel shutdown late still gets a
        // trigger instead of waiting for one; the whole window is still three minutes.
        JsonElement order = default;
        DateTime deadline = DateTime.UtcNow.AddSeconds(150);

        while (true)
        {
            try
            {
                order = await WaitForOrderAsync(customer, orderId,
                    candidate => candidate.GetProperty("status").GetString() != "Pending",
                    seconds: 20);
                break;
            }
            catch (InvalidOperationException) when (DateTime.UtcNow < deadline)
            {
                await CreateProductAsync(onHand: 1, price: 1000m);
            }
            catch (InvalidOperationException ex)
            {
                // The order never moved. The diagnostics come first because a CI annotation is
                // truncated at the end: whether the envelope is still in the outbox, was abandoned, or
                // was delivered to a queue nobody reads needs three different fixes.
                throw new InvalidOperationException(
                    $"{await fixture.OutboxStateAsync()}; consumers on `ordering`: {consumers}; " +
                    $"queues: {await fixture.QueuesAsync()}. {ex.Message}",
                    ex);
            }
        }

        order.GetProperty("status").GetString().ShouldBe("Confirmed");
        (await WaitForOnHandAsync(productId, 4)).GetProperty("onHand").GetInt32().ShouldBe(4);
        (await WaitForCartAsync(customer, candidate => candidate.GetProperty("items").GetArrayLength() == 0))
            .GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task S4_QuantityAboveStock_CancelsTheOrderOutOfStock()
    {
        Guid productId = await CreateProductAsync(onHand: 1, price: 70000m);
        var customer = "alice-s4";

        await AddItemAsync(customer, productId, 5);

        Guid orderId = await CheckoutAsync(customer);

        JsonElement order = await WaitForOrderAsync(customer, orderId, candidate =>
            candidate.GetProperty("status").GetString() == "Cancelled");

        order.GetProperty("cancelReason").GetString().ShouldBe("OutOfStock");
        (await WaitForOnHandAsync(productId, 1)).GetProperty("onHand").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task S6_TheSameCheckoutTwice_CreatesOneOrderAndNoDuplicateSideEffects()
    {
        Guid productId = await CreateProductAsync(onHand: 6, price: 30000m);
        var customer = "alice-s6";
        var orderId = Guid.CreateVersion7();
        CheckoutRequested checkout = new(
            orderId,
            Guid.CreateVersion7(),
            customer,
            [new CheckoutLine(productId, 1, 30000m)],
            null,
            30000m,
            0m,
            30000m,
            "VND");

        await fixture.Bus.InvokeAsync(checkout);
        await fixture.Bus.InvokeAsync(checkout);

        JsonElement order = await WaitForOrderAsync(customer, orderId, candidate =>
            candidate.GetProperty("status").GetString() != "Pending");

        order.GetProperty("status").GetString().ShouldBe("Confirmed");

        // One order, and the stock was spent once: a second reservation would have taken two units.
        JsonElement page = await OrdersAsync(customer);

        page.GetProperty("total").GetInt32().ShouldBe(1);
        (await WaitForOnHandAsync(productId, 5)).GetProperty("onHand").GetInt32().ShouldBe(5);
    }

    private async Task<Guid> CreateProductAsync(int onHand, decimal price)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(Admin(HttpMethod.Post, _productsPath, new
        {
            sku = $"SKU-{Guid.CreateVersion7():N}"[..16],
            name = "Flow product",
            description = "Ordering flow test.",
            category = "Coffee",
            price,
            currency = "VND",
            onHand,
        }));

        await EnsureAsync(response, HttpStatusCode.Created, $"POST {_productsPath}");

        return (await ReadJsonAsync(response)).GetProperty("id").GetGuid();
    }

    private async Task AddItemAsync(string customer, Guid productId, int quantity)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(
            As(customer, HttpMethod.Put, $"{_cartPath}/items/{productId}", new { quantity }));

        await EnsureAsync(response, HttpStatusCode.OK, $"PUT {_cartPath}/items/{productId}");
    }

    private async Task<Guid> CheckoutAsync(string customer)
    {
        HttpRequestMessage request = As(customer, HttpMethod.Post, $"{_cartPath}/checkout");
        request.Headers.Add("Idempotency-Key", $"key-{Guid.CreateVersion7():N}");

        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        await EnsureAsync(response, HttpStatusCode.Accepted, $"POST {_cartPath}/checkout");

        return (await ReadJsonAsync(response)).GetProperty("orderId").GetGuid();
    }

    private async Task<JsonElement> OrdersAsync(string customer)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(As(customer, HttpMethod.Get, _ordersPath));

        await EnsureAsync(response, HttpStatusCode.OK, $"GET {_ordersPath} as {customer}");

        return await ReadJsonAsync(response);
    }

    private Task<JsonElement> WaitForCartAsync(string customer, Func<JsonElement, bool> done) =>
        WaitForAsync(_cartPath, done, orderId: null, customer);

    private Task<JsonElement> WaitForOnHandAsync(Guid productId, int expected) =>
        WaitForAsync($"{_productsPath}/{productId}", candidate => candidate.GetProperty("onHand").GetInt32() == expected);

    private Task<JsonElement> WaitForOrderAsync(
        string customer,
        Guid orderId,
        Func<JsonElement, bool> done,
        int seconds = 30) =>
        WaitForAsync(
            _ordersPath,
            candidate =>
                candidate.TryGetProperty("status", out JsonElement status)
                && done(candidate),
            orderId,
            customer,
            seconds);

    private async Task<JsonElement> WaitForAsync(
        string path,
        Func<JsonElement, bool> done,
        Guid? orderId = null,
        string? customer = null,
        int seconds = 30)
    {
        string url = orderId is null ? path : $"{path}/{orderId}";
        DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
        JsonElement last = default;
        var refused = "(no answer)";

        while (DateTime.UtcNow < deadline)
        {
            using HttpResponseMessage response = await fixture.Client.SendAsync(
                customer is null ? Admin(HttpMethod.Get, url) : As(customer, HttpMethod.Get, url));

            if (response.IsSuccessStatusCode)
            {
                last = await ReadJsonAsync(response);

                if (done(last))
                {
                    return last;
                }
#pragma warning disable IDE0059 // the refusal is only read by the message below
                refused = "(answered, but not the expected state)";
#pragma warning restore IDE0059
            }
            else
            {
                refused = $"({(int)response.StatusCode}) {await response.Content.ReadAsStringAsync()}";
            }

            await Task.Delay(250);
        }

        throw new InvalidOperationException(
            $"'{url}' never reached the expected state; last answer was {last} and the last attempt {refused}. " +
            $"Host log: {fixture.RecentErrors}. Queues: {await fixture.QueuesAsync()}");
    }

    private async Task SetBehaviorAsync(string mode, double failRate, int delayMs)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(
            Admin(HttpMethod.Put, _behaviorPath, new { mode, failRate, delayMs }));

        await EnsureAsync(response, HttpStatusCode.OK, $"PUT {_behaviorPath}");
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

    private static HttpRequestMessage Admin(HttpMethod method, string path, object? body = null)
    {
        HttpRequestMessage request = new(method, path);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-Test-Roles", "admin");

        return request;
    }

    /// <summary>
    /// Asserts the status of a call and, when it is wrong, reports the call, the code and the body on
    /// one line: a CI log keeps only the first line of a failure, so that line has to be the whole
    /// diagnosis.
    /// </summary>
    private static async Task EnsureAsync(HttpResponseMessage response, HttpStatusCode expected, string what)
    {
        if (response.StatusCode == expected)
        {
            return;
        }

        string body = await response.Content.ReadAsStringAsync();

        throw new InvalidOperationException(
            $"{what} answered {(int)response.StatusCode} instead of {(int)expected}: {body}");
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        string json = await response.Content.ReadAsStringAsync();

        using var document = JsonDocument.Parse(json);

        return document.RootElement.Clone();
    }
}
