using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Shop.BuildingBlocks.Messaging;
using Shop.Messages.Catalog;
using Shop.Messages.Ordering;
using Shop.Modules.Catalog.Caching;
using Shop.Modules.Catalog.Contracts;
using Shop.Modules.Catalog.Data;
using Shop.Modules.Catalog.Handlers;
using Shouldly;
using Xunit;

namespace Shop.Modules.Catalog.Tests;

/// <summary>
/// P4.2: stock is a two-phase handshake with Ordering. Reserving holds units without taking them off
/// hand, releasing gives them back, confirming spends them - and every one of the three messages is
/// replayed here, because at-least-once delivery makes a replay the normal case, not an edge case.
/// </summary>
[Trait("Category", "Integration")]
[Collection(CatalogApiGroup.Name)]
public sealed class StockReservationTests(CatalogApiFixture fixture)
{
    private const string _productsPath = "/api/v1/catalog/products";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ReserveStock_HoldsEveryLineAndPublishesStockReserved()
    {
        ProductDto first = await CreateProductAsync(onHand: 5);
        ProductDto second = await CreateProductAsync(onHand: 3);
        RabbitQueue reserved = await OpenQueueAsync<StockReserved>("reserved");
        RabbitQueue failed = await OpenQueueAsync<StockReservationFailed>("failed");
        var orderId = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new ReserveStock(
            orderId,
            [new StockLine(first.Id, 2), new StockLine(second.Id, 3)]));

        StockReserved? confirmed = await NextAsync<StockReserved>(reserved, message => message.OrderId == orderId);

        confirmed.ShouldNotBeNull();

        // The second product is fully held by the first order, so a second order cannot take a unit.
        var otherOrder = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new ReserveStock(otherOrder, [new StockLine(second.Id, 1)]));

        StockReservationFailed? refused = await NextAsync<StockReservationFailed>(
            failed,
            message => message.OrderId == otherOrder);

        refused.ShouldNotBeNull();
        refused.Reason.ShouldBe("OutOfStock");
        refused.ProductIds.ShouldBe([second.Id]);
    }

    [Fact]
    public async Task ReserveStock_WhenOneLineIsShort_ReservesNothingAtAll()
    {
        ProductDto plenty = await CreateProductAsync(onHand: 10);
        ProductDto scarce = await CreateProductAsync(onHand: 1);
        RabbitQueue reserved = await OpenQueueAsync<StockReserved>("reserved");
        RabbitQueue failed = await OpenQueueAsync<StockReservationFailed>("failed");
        var orderId = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new ReserveStock(
            orderId,
            [new StockLine(plenty.Id, 2), new StockLine(scarce.Id, 2)]));

        StockReservationFailed? refused = await NextAsync<StockReservationFailed>(
            failed,
            message => message.OrderId == orderId);

        refused.ShouldNotBeNull();
        refused.ProductIds.ShouldBe([scarce.Id]);
        (await RowsAsync(orderId, "Reserved")).ShouldBe(0);

        // The line that could have been reserved was not: all-or-nothing, so plenty is still free.
        var retry = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new ReserveStock(retry, [new StockLine(plenty.Id, 10)]));

        (await NextAsync<StockReserved>(reserved, message => message.OrderId == retry)).ShouldNotBeNull();
    }

    [Fact]
    public async Task ReserveStock_ReplayHoldsTheStockOnlyOnce()
    {
        ProductDto product = await CreateProductAsync(onHand: 4);
        RabbitQueue reserved = await OpenQueueAsync<StockReserved>("reserved");
        RabbitQueue failed = await OpenQueueAsync<StockReservationFailed>("failed");
        var orderId = Guid.CreateVersion7();
        ReserveStock message = new(orderId, [new StockLine(product.Id, 2)]);

        await fixture.Bus.InvokeAsync(message);
        await fixture.Bus.InvokeAsync(message);

        (await NextAsync<StockReserved>(reserved, candidate => candidate.OrderId == orderId)).ShouldNotBeNull();
        (await RowsAsync(orderId, "Reserved")).ShouldBe(1);

        // Two units are held, two are left: a second order can take exactly those two.
        var otherOrder = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new ReserveStock(otherOrder, [new StockLine(product.Id, 2)]));

        (await NextAsync<StockReserved>(reserved, candidate => candidate.OrderId == otherOrder)).ShouldNotBeNull();

        var thirdOrder = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new ReserveStock(thirdOrder, [new StockLine(product.Id, 1)]));

        (await NextAsync<StockReservationFailed>(failed, candidate => candidate.OrderId == thirdOrder))
            .ShouldNotBeNull();
    }

    [Fact]
    public async Task ReleaseStock_GivesTheUnitsBackAndReplaysQuietly()
    {
        ProductDto product = await CreateProductAsync(onHand: 2);
        RabbitQueue released = await OpenQueueAsync<StockReleased>("released");
        RabbitQueue reserved = await OpenQueueAsync<StockReserved>("reserved");
        var orderId = Guid.CreateVersion7();
        ReleaseStock release = new(orderId);

        await fixture.Bus.InvokeAsync(new ReserveStock(orderId, [new StockLine(product.Id, 2)]));
        (await NextAsync<StockReserved>(reserved, message => message.OrderId == orderId)).ShouldNotBeNull();

        await fixture.Bus.InvokeAsync(release);

        (await NextAsync<StockReleased>(released, message => message.OrderId == orderId)).ShouldNotBeNull();

        // The hold is gone but the row stays, marked Released: the audit trail is part of the design.
        (await RowsAsync(orderId, "Reserved")).ShouldBe(0);
        (await RowsAsync(orderId, "Released")).ShouldBe(1);

        // The units are available again...
        var otherOrder = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new ReserveStock(otherOrder, [new StockLine(product.Id, 2)]));
        (await NextAsync<StockReserved>(reserved, message => message.OrderId == otherOrder)).ShouldNotBeNull();

        // ...and a replayed release for the finished order changes nothing and is not an error.
        await fixture.Bus.InvokeAsync(release);

        (await NextAsync<StockReleased>(released, message => message.OrderId == orderId)).ShouldNotBeNull();
        (await RowsAsync(orderId, "Released")).ShouldBe(1);
        (await RowsAsync(otherOrder, "Reserved")).ShouldBe(1);
    }

    [Fact]
    public async Task OrderConfirmed_SpendsTheReservationExactlyOnce()
    {
        ProductDto product = await CreateProductAsync(onHand: 5);
        var orderId = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new ReserveStock(orderId, [new StockLine(product.Id, 2)]));

        // Holding stock does not take it off hand: the warehouse still has five.
        (await OnHandAsync(product.Id)).ShouldBe(5);

        OrderConfirmed confirmed = new(orderId, "alice", [new OrderedLine(product.Id, 2)]);

        await fixture.Bus.InvokeAsync(confirmed);

        (await OnHandAsync(product.Id)).ShouldBe(3);
        (await RowsAsync(orderId, "Reserved")).ShouldBe(0);
        (await RowsAsync(orderId, "Committed")).ShouldBe(1);

        // A replayed confirmation must not spend the units a second time.
        await fixture.Bus.InvokeAsync(confirmed);

        (await OnHandAsync(product.Id)).ShouldBe(3);
    }

    [Fact]
    public async Task OrderConfirmed_TwoDeliveriesAtOnce_SpendTheUnitsOnce()
    {
        ProductDto product = await CreateProductAsync(onHand: 5);
        var orderId = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new ReserveStock(orderId, [new StockLine(product.Id, 2)]));

        OrderConfirmed confirmed = new(orderId, "alice", [new OrderedLine(product.Id, 2)]);

        // Two connections and two transactions, the way a redelivery that overlapped the first
        // delivery runs. Both read the hold before either committed, and without the row lock both
        // take two units off hand - the phase-6 gate saw exactly that: one confirmed order of two,
        // `on_hand` short by four (docs/QUESTIONS.md Q27).
        await Task.WhenAll(SpendAsync(confirmed), SpendAsync(confirmed))
            .WaitAsync(TimeSpan.FromSeconds(30));

        (await OnHandAsync(product.Id)).ShouldBe(3);
        (await RowsAsync(orderId, "Committed")).ShouldBe(1);
    }

    private async Task SpendAsync(OrderConfirmed message)
    {
        using IServiceScope scope = fixture.Services.CreateScope();
        CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        IProductCache cache = scope.ServiceProvider.GetRequiredService<IProductCache>();

        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();

        await StockReservationHandler.Handle(message, db, cache);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private async Task<RabbitQueue> OpenQueueAsync<TMessage>(string suffix) =>
        await fixture.Rabbit.BindQueueAsync(
            MessagingOptions.DefaultExchange,
            $"stock-{suffix}-{Guid.CreateVersion7():N}",
            MessagingConventions.RoutingKey<TMessage>());

    private async Task<ProductDto> CreateProductAsync(int onHand)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(
            Admin(HttpMethod.Post, _productsPath, new
            {
                sku = $"SKU-{Guid.CreateVersion7():N}"[..16],
                name = "Stock product",
                description = "Reservation tests.",
                category = "Coffee",
                price = 50000m,
                currency = "VND",
                onHand,
            }));

        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);

        ProductDto? product = JsonSerializer.Deserialize<ProductDto>(body, _json);

        product.ShouldNotBeNull();

        return product;
    }

    private async Task<int> OnHandAsync(Guid productId)
    {
        ProductDto? product = JsonSerializer.Deserialize<ProductDto>(
            await fixture.Client.GetStringAsync($"{_productsPath}/{productId}"),
            _json);

        product.ShouldNotBeNull();

        return product.OnHand;
    }

    private async Task<int> RowsAsync(Guid orderId, string state)
    {
        using IServiceScope scope = fixture.Services.CreateScope();
        CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();

        return await db.Database
            .SqlQuery<int>($"select count(*)::int as \"Value\" from catalog.reservations where order_id = {orderId} and state = {state}")
            .SingleAsync();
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
}
