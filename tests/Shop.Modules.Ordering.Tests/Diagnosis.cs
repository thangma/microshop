using System.Globalization;
using System.Net.Http.Json;
using Npgsql;
using Shop.Messages.Cart;
using Xunit;

namespace Shop.Modules.Ordering.Tests;

/// <summary>TEMPORARY: reports what a checkout against a real product leaves behind.</summary>
[Trait("Category", "Integration")]
[Collection(OrderFlowGroup.Name)]
public sealed class Diagnosis(OrderFlowFixture fixture)
{
    [Fact]
    public async Task WhatAHandledCheckoutLeavesBehind()
    {
        HttpRequestMessage behavior = new(HttpMethod.Put, "/api/v1/payment/mock/behavior")
        {
            Content = JsonContent.Create(new { mode = "timeout", failRate = 0.0, delayMs = 0 }),
        };
        behavior.Headers.Add("X-Test-Roles", "admin");

        using HttpResponseMessage behaved = await fixture.Client.SendAsync(behavior);

        if (!behaved.IsSuccessStatusCode)
        {
            Assert.Fail($"behavior: {(int)behaved.StatusCode} {await behaved.Content.ReadAsStringAsync()}");
        }

        HttpRequestMessage create = new(HttpMethod.Post, "/api/v1/catalog/products")
        {
            Content = JsonContent.Create(new
            {
                sku = $"SKU-{Guid.CreateVersion7():N}"[..16],
                name = "Diag product",
                description = "Diagnosis.",
                category = "Coffee",
                price = 1000m,
                currency = "VND",
                onHand = 8,
            }),
        };
        create.Headers.Add("X-Test-Roles", "admin");

        using HttpResponseMessage created = await fixture.Client.SendAsync(create);
        string body = await created.Content.ReadAsStringAsync();

        if (!created.IsSuccessStatusCode)
        {
            Assert.Fail($"create product: {(int)created.StatusCode} {body}");
        }

        Guid productId = System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
        var orderId = Guid.CreateVersion7();
        var checkout = new CheckoutRequested(
            orderId,
            Guid.CreateVersion7(),
            "alice-diag",
            [new CheckoutLine(productId, 1, 1000m)],
            null,
            1000m,
            0m,
            1000m,
            "VND");

        await fixture.Bus.PublishAsync(checkout);

        // Give the reservation time to land, then fire the timer the saga would have scheduled.
        await Task.Delay(4000);
        await fixture.Bus.PublishAsync(new Shop.Modules.Ordering.Sagas.OrderPaymentTimeout(orderId, TimeSpan.FromSeconds(3)));
        await Task.Delay(6000);

        List<string> found = [];

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        foreach (string query in (string[])
                 [
                     "select status from ordering.orders where id = @id",
                     "select state from catalog.reservations where order_id = @id",
                     "select count(*) from payment.payments where order_id = @id",
                     "select count(*) from wolverine_core.order_saga",
                     "select count(*) from wolverine_core.wolverine_outgoing_envelopes",
                     "select count(*) from wolverine_core.wolverine_dead_letters",
                     "select state from wolverine_core.order_saga where id = @id",
                     "select string_agg(message_type || '@' || coalesce(execution_time::text, 'now'), ',') from wolverine_core.wolverine_incoming_envelopes",
                     "select string_agg(message_type, ',') from wolverine_core.wolverine_outgoing_envelopes",
                     "select string_agg(message_type || ' => ' || exception_message, ' || ') from wolverine_core.wolverine_dead_letters",
                 ])
        {
            found.Add(await ScalarAsync(connection, query, orderId));
        }

        found.Add($"queues: {await fixture.QueuesAsync()}");

        Assert.Fail(string.Join("; ", found));
    }

    private static async Task<string> ScalarAsync(NpgsqlConnection connection, string query, Guid orderId)
    {
        try
        {
            await using var command = new NpgsqlCommand(query, connection);
            command.Parameters.AddWithValue("id", orderId);
            object? value = await command.ExecuteScalarAsync();

            return $"{query[(query.LastIndexOf(' ') + 1)..]}={Convert.ToString(value, CultureInfo.InvariantCulture)}";
        }
        catch (Exception ex)
        {
            return $"{query} -> {ex.GetType().Name}: {ex.Message}";
        }
    }
}
