using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shop.BuildingBlocks.Messaging;
using Shop.Messages.Catalog;
using Shop.Modules.Catalog.Contracts;
using Shouldly;
using Xunit;

namespace Shop.Modules.Catalog.Tests;

/// <summary>
/// P2.3: a product change and its event commit together. A committed change puts one message on
/// <c>shop.events</c>; a rolled back transaction puts nothing there and leaves no row behind.
/// </summary>
[Trait("Category", "Integration")]
[Collection(CatalogApiGroup.Name)]
public sealed class CatalogOutboxTests(CatalogApiFixture fixture)
{
    private const string _productsPath = "/api/v1/catalog/products";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task CreateProduct_PublishesProductUpsertedToShopEvents()
    {
        RabbitQueue queue = await OpenQueueAsync("created");
        string sku = NewSku();

        using HttpResponseMessage response = await CreateAsync(sku);

        string body = await response.Content.ReadAsStringAsync();
        fixture.Logs.Snapshot().ShouldBe(string.Empty, "the host logged an error while creating the product");
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);

        ProductUpserted? published = await NextAsync<ProductUpserted>(queue, message => message.Sku == sku);

        published.ShouldNotBeNull();
        published.Name.ShouldBe("Outbox product");
        published.Category.ShouldBe("Coffee");
        published.Price.ShouldBe(50000m);
        published.Currency.ShouldBe("VND");
        published.Version.ShouldBe(1);
    }

    [Fact]
    public async Task UpdateProduct_PublishesTheNextVersion()
    {
        RabbitQueue queue = await OpenQueueAsync("updated");
        string sku = NewSku();

        ProductDto created = await CreateProductAsync(sku);

        (await NextAsync<ProductUpserted>(queue, message => message.Sku == sku)).ShouldNotBeNull();

        using HttpResponseMessage response = await fixture.Client.SendAsync(
            Admin(HttpMethod.Put, $"{_productsPath}/{created.Id}", new
            {
                name = "Outbox product v2",
                description = "Changed.",
                category = "Coffee",
                price = 60000m,
                currency = "VND",
            }));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        ProductUpserted? published = await NextAsync<ProductUpserted>(queue, message => message.Sku == sku);

        published.ShouldNotBeNull();
        published.Name.ShouldBe("Outbox product v2");
        published.Version.ShouldBe(2);
    }

    [Fact]
    public async Task DeleteProduct_PublishesProductDeleted()
    {
        RabbitQueue queue = await OpenQueueAsync("deleted");
        string sku = NewSku();

        ProductDto created = await CreateProductAsync(sku);

        // Drain the create event first: the queue only holds bodies, so a leftover upsert would
        // deserialize into ProductDeleted and pretend to be the deletion.
        (await NextAsync<ProductUpserted>(queue, message => message.Sku == sku)).ShouldNotBeNull();

        using HttpResponseMessage response = await fixture.Client.SendAsync(
            Admin(HttpMethod.Delete, $"{_productsPath}/{created.Id}"));
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        ProductDeleted? published = await NextAsync<ProductDeleted>(
            queue,
            message => message.ProductId == created.Id);

        published.ShouldNotBeNull();
        published.Version.ShouldBe(2);
    }

    [Fact]
    public async Task RolledBackTransaction_PublishesNothingAndKeepsNoRow()
    {
        RabbitQueue queue = await OpenQueueAsync("rollback");
        string sku = NewSku();
        var productId = Guid.CreateVersion7();

        await Should.ThrowAsync<Exception>(async () =>
            await fixture.Bus.InvokeAsync(new ForceRollbackCommand(productId, sku)));

        (await queue.NextAsync(TimeSpan.FromSeconds(5))).ShouldBeNull();

        using HttpResponseMessage fetched = await fixture.Client.GetAsync($"{_productsPath}/{productId}");
        fetched.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private async Task<RabbitQueue> OpenQueueAsync(string suffix)
    {
        RabbitQueue queue = await fixture.Rabbit.BindQueueAsync(
            MessagingOptions.DefaultExchange,
            $"outbox-{suffix}-{Guid.CreateVersion7():N}");

        // Startup probes the migrations table before it exists; that entry is not this test's business.
        fixture.Logs.Clear();

        return queue;
    }

    private async Task<HttpResponseMessage> CreateAsync(string sku)
    {
        return await fixture.Client.SendAsync(
            Admin(HttpMethod.Post, _productsPath, new
            {
                sku,
                name = "Outbox product",
                description = "Published by the transactional outbox.",
                category = "Coffee",
                price = 50000m,
                currency = "VND",
                onHand = 5,
            }));
    }

    private async Task<ProductDto> CreateProductAsync(string sku)
    {
        using HttpResponseMessage response = await CreateAsync(sku);
        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);

        ProductDto? product = JsonSerializer.Deserialize<ProductDto>(body, _json);

        product.ShouldNotBeNull();

        return product;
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

    private static string NewSku() => $"SKU-{Guid.CreateVersion7():N}"[..16];
}

/// <summary>The message shapes are a contract (docs/CONTRACTS.md section 1): pin them.</summary>
[Trait("Category", "Unit")]
public sealed class ProductEventContractTests
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void ProductUpserted_SerializesToTheContractShape()
    {
        ProductUpserted message = new(
            Guid.Parse("0194f0a0-0000-7000-8000-000000000001"),
            "SKU-1",
            "Name",
            "Description",
            "Coffee",
            125000m,
            "VND",
            3);

        JsonSerializer.Serialize(message, _json).ShouldBe(
            """{"productId":"0194f0a0-0000-7000-8000-000000000001","sku":"SKU-1","name":"Name","description":"Description","category":"Coffee","price":125000,"currency":"VND","version":3}""");
    }

    [Fact]
    public void ProductDeleted_SerializesToTheContractShape()
    {
        ProductDeleted message = new(Guid.Parse("0194f0a0-0000-7000-8000-000000000002"), 4);

        JsonSerializer.Serialize(message, _json).ShouldBe(
            """{"productId":"0194f0a0-0000-7000-8000-000000000002","version":4}""");
    }
}
