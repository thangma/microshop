using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shop.Modules.Catalog.Contracts;
using Shouldly;
using Xunit;

namespace Shop.Modules.Catalog.Tests;

[Trait("Category", "Integration")]
public sealed class CatalogEndpointsTests(CatalogApiFixture fixture) : IClassFixture<CatalogApiFixture>
{
    private const string _productsPath = "/api/v1/catalog/products";

    [Fact]
    public async Task ListProducts_Public_ReturnsAPageOfProducts()
    {
        await CreateProductAsync();

        using HttpRequestMessage request = Request(HttpMethod.Get, $"{_productsPath}?page=1&pageSize=5");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement page = await ReadJsonAsync(response);

        page.GetProperty("page").GetInt32().ShouldBe(1);
        page.GetProperty("pageSize").GetInt32().ShouldBe(5);
        page.GetProperty("total").GetInt32().ShouldBeGreaterThan(0);
        page.GetProperty("items").GetArrayLength().ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task ListProducts_InvalidPageSize_Returns400ProblemDetails()
    {
        using HttpRequestMessage request = Request(HttpMethod.Get, $"{_productsPath}?pageSize=500");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemTypeAsync(response)).ShouldBe("https://shop.local/problems/invalid-paging");
    }

    [Fact]
    public async Task GetProduct_Existing_ReturnsTheProductAndCachesIt()
    {
        ProductDto product = await CreateProductAsync();

        using HttpRequestMessage request = Request(HttpMethod.Get, $"{_productsPath}/{product.Id}");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        ProductDto? fetched = await response.Content.ReadFromJsonAsync<ProductDto>();

        fetched.ShouldNotBeNull();
        fetched.Id.ShouldBe(product.Id);
        fetched.Sku.ShouldBe(product.Sku);

        ProductDto? cached = await fixture.Cache.GetAsync(product.Id, CancellationToken.None);

        cached.ShouldNotBeNull();
        cached.Id.ShouldBe(product.Id);
    }

    [Fact]
    public async Task GetProduct_Unknown_Returns404ProblemDetails()
    {
        using HttpRequestMessage request = Request(HttpMethod.Get, $"{_productsPath}/{Guid.CreateVersion7()}");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        mediaType.ShouldBe("application/problem+json");
        (await ProblemTypeAsync(response)).ShouldBe("https://shop.local/problems/product-not-found");
    }

    [Fact]
    public async Task CreateProduct_WithoutToken_Returns401()
    {
        using HttpRequestMessage request = Request(HttpMethod.Post, _productsPath, NewProduct());
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreateProduct_AsCustomer_Returns403()
    {
        using HttpRequestMessage request = Request(HttpMethod.Post, _productsPath, NewProduct(), "customer");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task CreateProduct_AsAdmin_Returns201WithLocation()
    {
        string sku = UniqueSku();

        using HttpRequestMessage request = Request(HttpMethod.Post, _productsPath, NewProduct(sku: sku), "admin");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        response.Headers.Location.ShouldNotBeNull();

        ProductDto? created = await response.Content.ReadFromJsonAsync<ProductDto>();

        created.ShouldNotBeNull();
        created.Sku.ShouldBe(sku);
        created.Version.ShouldBe(1);
        created.Currency.ShouldBe("VND");
    }

    [Fact]
    public async Task CreateProduct_InvalidBody_Returns400WithFieldErrors()
    {
        using HttpRequestMessage request = Request(HttpMethod.Post, _productsPath, new { }, "admin");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        JsonElement problem = await ReadJsonAsync(response);
        JsonElement errors = problem.GetProperty("errors");

        errors.TryGetProperty("sku", out _).ShouldBeTrue();
        errors.TryGetProperty("name", out _).ShouldBeTrue();
        errors.TryGetProperty("category", out _).ShouldBeTrue();
        errors.TryGetProperty("price", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task CreateProduct_DuplicateSku_Returns409ProblemDetails()
    {
        ProductDto product = await CreateProductAsync();

        using HttpRequestMessage request = Request(HttpMethod.Post, _productsPath, NewProduct(sku: product.Sku), "admin");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ProblemTypeAsync(response)).ShouldBe("https://shop.local/problems/duplicate-sku");
    }

    [Fact]
    public async Task UpdateProduct_AsAdmin_IncrementsVersionAndEvictsTheCache()
    {
        ProductDto product = await CreateProductAsync();

        using (HttpRequestMessage warmUp = Request(HttpMethod.Get, $"{_productsPath}/{product.Id}"))
        {
            using HttpResponseMessage cached = await fixture.Client.SendAsync(warmUp);
            cached.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using HttpRequestMessage request = Request(
            HttpMethod.Put,
            $"{_productsPath}/{product.Id}",
            new { name = "Renamed product", description = "updated", category = product.Category, price = 99000m, currency = "VND" },
            "admin");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        ProductDto? updated = await response.Content.ReadFromJsonAsync<ProductDto>();

        updated.ShouldNotBeNull();
        updated.Name.ShouldBe("Renamed product");
        updated.Price.ShouldBe(99000m);
        updated.Version.ShouldBe(product.Version + 1);
        fixture.Cache.Evicted.ShouldContain(product.Id);
    }

    [Fact]
    public async Task UpdateProduct_Unknown_Returns404ProblemDetails()
    {
        using HttpRequestMessage request = Request(
            HttpMethod.Put,
            $"{_productsPath}/{Guid.CreateVersion7()}",
            new { name = "x", description = "y", category = "Coffee", price = 1000m, currency = "VND" },
            "admin");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeleteProduct_AsAdmin_Returns204AndThenTheProductIsGone()
    {
        ProductDto product = await CreateProductAsync();

        using (HttpRequestMessage request = Request(HttpMethod.Delete, $"{_productsPath}/{product.Id}", roles: "admin"))
        {
            using HttpResponseMessage response = await fixture.Client.SendAsync(request);

            response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using HttpRequestMessage get = Request(HttpMethod.Get, $"{_productsPath}/{product.Id}");
        using HttpResponseMessage missing = await fixture.Client.SendAsync(get);

        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        fixture.Cache.Evicted.ShouldContain(product.Id);
    }

    [Fact]
    public async Task UpdateStock_AsAdmin_ChangesOnHand()
    {
        ProductDto product = await CreateProductAsync(onHand: 3);

        using HttpRequestMessage request = Request(
            HttpMethod.Put,
            $"{_productsPath}/{product.Id}/stock",
            new { onHand = 42 },
            "admin");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using HttpRequestMessage get = Request(HttpMethod.Get, $"{_productsPath}/{product.Id}");
        using HttpResponseMessage fetched = await fixture.Client.SendAsync(get);
        ProductDto? reloaded = await fetched.Content.ReadFromJsonAsync<ProductDto>();

        reloaded.ShouldNotBeNull();
        reloaded.OnHand.ShouldBe(42);
    }

    [Fact]
    public async Task UpdateStock_NegativeOnHand_Returns400ProblemDetails()
    {
        ProductDto product = await CreateProductAsync();

        using HttpRequestMessage request = Request(
            HttpMethod.Put,
            $"{_productsPath}/{product.Id}/stock",
            new { onHand = -1 },
            "admin");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private static object NewProduct(string? sku = null) => new
    {
        sku = sku ?? UniqueSku(),
        name = "Test product",
        description = "A product created by the Catalog integration tests.",
        category = "Coffee",
        price = 125000m,
        currency = "VND",
        onHand = 10,
    };

    private static string UniqueSku() => $"SKU-{Guid.CreateVersion7():N}"[..16];

    private static HttpRequestMessage Request(HttpMethod method, string path, object? body = null, string? roles = null)
    {
        HttpRequestMessage request = new(method, path);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (roles is not null)
        {
            request.Headers.Add("X-Test-Roles", roles);
        }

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

        return problem.GetProperty("type").GetString();
    }

    private async Task<ProductDto> CreateProductAsync(string? sku = null, int onHand = 10)
    {
        using HttpRequestMessage request = Request(HttpMethod.Post, _productsPath, NewProduct(sku), "admin");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);

        ProductDto? product = await response.Content.ReadFromJsonAsync<ProductDto>();

        product.ShouldNotBeNull();

        return product;
    }
}
