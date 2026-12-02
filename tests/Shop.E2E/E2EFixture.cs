using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Shop.E2E;

/// <summary>
/// The running stack as a black box: the gateway, the Payment mock control and Keycloak, all reached
/// over HTTP only (docs/TESTING.md section 4: an E2E test goes through the gateway). Nothing here
/// references a Shop assembly on purpose - an E2E test that could reach into a module would not be
/// testing the deployed system.
/// </summary>
public sealed class E2EFixture : IAsyncLifetime
{
    private static readonly TimeSpan _pollTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Gateway base address; <c>SHOP_E2E_GATEWAY</c>, else the compose default.</summary>
    public Uri Gateway { get; } = Address("SHOP_E2E_GATEWAY", "http://localhost:8080");

    /// <summary>Payment base address, used for the mock switch only; <c>SHOP_E2E_PAYMENT</c>.</summary>
    public Uri Payment { get; } = Address("SHOP_E2E_PAYMENT", "http://localhost:5103");

    /// <summary>Keycloak base address; <c>SHOP_E2E_KEYCLOAK</c>.</summary>
    public Uri Keycloak { get; } = Address("SHOP_E2E_KEYCLOAK", "http://localhost:8180");

    /// <summary>Client for the gateway, without a default token.</summary>
    public HttpClient Client { get; } = new() { BaseAddress = Address("SHOP_E2E_GATEWAY", "http://localhost:8080") };

    /// <summary>Token of <c>alice</c>, who has the <c>customer</c> role.</summary>
    public string AliceToken { get; private set; } = string.Empty;

    /// <summary>Token of <c>admin</c>, who has <c>admin</c> and <c>customer</c>.</summary>
    public string AdminToken { get; private set; } = string.Empty;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await RequireStackAsync().ConfigureAwait(false);

        AliceToken = await TokenAsync("alice").ConfigureAwait(false);
        AdminToken = await TokenAsync("admin").ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task DisposeAsync()
    {
        Client.Dispose();

        return Task.CompletedTask;
    }

    /// <summary>Sends a request with an optional bearer token.</summary>
    /// <param name="method">HTTP method.</param>
    /// <param name="path">Path below the gateway.</param>
    /// <param name="token">Bearer token, or <c>null</c> to stay anonymous.</param>
    /// <param name="body">JSON body, or <c>null</c>.</param>
    /// <param name="headers">Extra headers.</param>
    /// <returns>The response and, when it carries JSON, the parsed document.</returns>
    public async Task<(HttpResponseMessage Response, JsonDocument? Body)> SendAsync(
        HttpMethod method,
        string path,
        string? token,
        object? body = null,
        params (string Name, string Value)[] headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        using var request = new HttpRequestMessage(method, path);

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        foreach ((string name, string value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        HttpResponseMessage response = await Client.SendAsync(request).ConfigureAwait(false);

        string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

        JsonDocument? document = text.Length > 0 && response.Content.Headers.ContentType?.MediaType == "application/json"
            ? JsonDocument.Parse(text)
            : null;

        return (response, document);
    }

    /// <summary>Creates a product through the gateway as the admin.</summary>
    /// <param name="price">Price in VND.</param>
    /// <param name="onHand">Initial stock.</param>
    /// <returns>The new product id.</returns>
    public async Task<Guid> CreateProductAsync(decimal price, int onHand)
    {
        string sku = NewSku();

        (HttpResponseMessage response, JsonDocument? body) = await SendAsync(
            HttpMethod.Post,
            "/bff/web/products",
            AdminToken,
            new
            {
                sku,
                name = $"E2E coffee {sku}",
                description = "Created by tests/Shop.E2E",
                category = "Coffee",
                price,
                currency = "VND",
                onHand,
            }).ConfigureAwait(false);

        using (response)
        using (body)
        {
            Ensure(response, System.Net.HttpStatusCode.Created, "POST /bff/web/products");

            return body!.RootElement.GetProperty("id").GetGuid();
        }
    }

    /// <summary>Adds a product to alice's cart.</summary>
    /// <param name="productId">Product to add.</param>
    /// <param name="quantity">Units.</param>
    /// <returns>A task that completes when the cart accepted the line.</returns>
    public async Task AddToCartAsync(Guid productId, int quantity)
    {
        (HttpResponseMessage response, JsonDocument? body) = await SendAsync(
            HttpMethod.Put,
            $"/bff/web/cart/items/{productId}",
            AliceToken,
            new { quantity }).ConfigureAwait(false);

        using (response)
        using (body)
        {
            Ensure(response, System.Net.HttpStatusCode.OK, $"PUT /bff/web/cart/items/{productId}");
        }
    }

    /// <summary>Checks out alice's cart and returns the order id, with a fresh idempotency key.</summary>
    /// <returns>The order id.</returns>
    public async Task<Guid> CheckoutAsync()
    {
        (HttpResponseMessage response, JsonDocument? body) = await SendAsync(
            HttpMethod.Post,
            "/bff/web/cart/checkout",
            AliceToken,
            headers: [("Idempotency-Key", Guid.CreateVersion7().ToString())]).ConfigureAwait(false);

        using (response)
        using (body)
        {
            Ensure(response, System.Net.HttpStatusCode.Accepted, "POST /bff/web/cart/checkout");

            return body!.RootElement.GetProperty("orderId").GetGuid();
        }
    }

    /// <summary>Polls an order until it reaches <paramref name="status"/>, tolerating the 404 of eventual consistency.</summary>
    /// <param name="orderId">Order to watch.</param>
    /// <param name="status">Expected status, <c>Confirmed</c> or <c>Cancelled</c>.</param>
    /// <returns>The order document.</returns>
    public async Task<JsonDocument> WaitForOrderAsync(Guid orderId, string status)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + _pollTimeout;
        var last = "no answer";

        while (DateTimeOffset.UtcNow < deadline)
        {
            (HttpResponseMessage response, JsonDocument? body) = await SendAsync(
                HttpMethod.Get,
                $"/bff/web/orders/{orderId}",
                AliceToken).ConfigureAwait(false);

            using (response)
            {
                string text = body?.RootElement.GetRawText() ?? string.Empty;

                if (response.StatusCode == System.Net.HttpStatusCode.OK)
                {
                    if (body!.RootElement.GetProperty("status").GetString() == status)
                    {
                        return body;
                    }

                    last = text;
                    body.Dispose();
                }
                else if (response.StatusCode != System.Net.HttpStatusCode.NotFound)
                {
                    Ensure(response, System.Net.HttpStatusCode.OK, $"GET /bff/web/orders/{orderId}");
                }
                else
                {
                    last = text;
                    body?.Dispose();
                }
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }

        throw new InvalidOperationException(string.Create(
            CultureInfo.InvariantCulture,
            $"the order {orderId} did not reach {status} within {_pollTimeout.TotalSeconds} s (last: {last})"));
    }

    /// <summary>Reads a property of a product through the gateway.</summary>
    /// <param name="productId">Product to read.</param>
    /// <param name="property">camelCase property name.</param>
    /// <returns>The raw text of the property.</returns>
    public async Task<string> ProductPropertyAsync(Guid productId, string property)
    {
        (HttpResponseMessage response, JsonDocument? body) = await SendAsync(
            HttpMethod.Get,
            $"/bff/web/products/{productId}",
            AliceToken).ConfigureAwait(false);

        using (response)
        using (body)
        {
            Ensure(response, System.Net.HttpStatusCode.OK, $"GET /bff/web/products/{productId}");

            JsonElement product = body!.RootElement.GetProperty("product");

            return product.GetProperty(property).GetRawText();
        }
    }

    /// <summary>The number of lines in alice's cart.</summary>
    /// <returns>The line count.</returns>
    public async Task<int> CartLinesAsync()
    {
        (HttpResponseMessage response, JsonDocument? body) = await SendAsync(
            HttpMethod.Get,
            "/bff/web/cart",
            AliceToken).ConfigureAwait(false);

        using (response)
        using (body)
        {
            Ensure(response, System.Net.HttpStatusCode.OK, "GET /bff/web/cart");

            return body!.RootElement.GetProperty("items").GetArrayLength();
        }
    }

    /// <summary>Sets the payment mock mode through the Payment service itself.</summary>
    /// <param name="mode"><c>success</c>, <c>fail</c>, <c>timeout</c> or <c>random</c>.</param>
    /// <returns>A task that completes when the mock accepted the mode.</returns>
    public async Task SetPaymentModeAsync(string mode)
    {
        using var client = new HttpClient { BaseAddress = Payment };
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/payment/mock/behavior")
        {
            Content = JsonContent.Create(new { mode }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AdminToken);

        using HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false);

        Ensure(response, System.Net.HttpStatusCode.OK, $"PUT {Payment}api/v1/payment/mock/behavior");
    }

    /// <summary>Asserts a status code and quotes the body when it does not match.</summary>
    /// <param name="response">The response.</param>
    /// <param name="expected">Expected status.</param>
    /// <param name="what">The call, for the message.</param>
    public static void Ensure(HttpResponseMessage response, System.Net.HttpStatusCode expected, string what)
    {
        ArgumentNullException.ThrowIfNull(response);

        if (response.StatusCode != expected)
        {
            throw new InvalidOperationException(
                $"{what} answered {(int)response.StatusCode}, expected {(int)expected}");
        }
    }

    private static string NewSku() => string.Create(
        CultureInfo.InvariantCulture,
        $"E2E-{DateTime.UtcNow:HHmmss}-{Random.Shared.Next(1000, 9999)}");

    private static Uri Address(string variable, string fallback)
    {
        string value = Environment.GetEnvironmentVariable(variable) ?? fallback;

        return new Uri(value, UriKind.Absolute);
    }

    private async Task RequireStackAsync()
    {
        using var probe = new HttpClient { BaseAddress = Gateway, Timeout = TimeSpan.FromSeconds(10) };

        try
        {
            using HttpResponseMessage response = await probe.GetAsync("/health/ready").ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"GET {Gateway}health/ready answered {(int)response.StatusCode}");
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException(
                $"the stack is not up at {Gateway}: start it with " +
                "`docker compose -f deploy/docker-compose.yml --profile core --profile apps up -d --wait`, " +
                "or point SHOP_E2E_GATEWAY at a running gateway.",
                exception);
        }
    }

    private async Task<string> TokenAsync(string userName)
    {
        using var client = new HttpClient { BaseAddress = Keycloak };

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "password",
            ["client_id"] = "shop-cli",
            ["username"] = userName,
            ["password"] = userName,
            ["scope"] = "openid",
        });

        using HttpResponseMessage response = await client
            .PostAsync("/realms/shop/protocol/openid-connect/token", form)
            .ConfigureAwait(false);

        Ensure(response, System.Net.HttpStatusCode.OK, $"POST {Keycloak}realms/shop/protocol/openid-connect/token");

        using JsonDocument token = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));

        return token.RootElement.GetProperty("access_token").GetString()!;
    }
}
