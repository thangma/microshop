using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shop.Messages.Cart;
using Shop.Modules.Ordering.Data;
using Xunit;

namespace Shop.Modules.Ordering.Tests;

/// <summary>TEMPORARY: reports what a checkout leaves behind, through the broker and locally.</summary>
[Trait("Category", "Integration")]
[Collection(OrderFlowGroup.Name)]
public sealed class Diagnosis(OrderFlowFixture fixture)
{
    [Fact]
    public async Task ThroughTheBroker() => Assert.Fail(await ProbeAsync("published", async checkout =>
        await fixture.Bus.PublishAsync(checkout)));

    [Fact]
    public async Task Locally() => Assert.Fail(await ProbeAsync("invoked", async checkout =>
        await fixture.Bus.InvokeAsync(checkout)));

    private static CheckoutRequested Checkout(Guid orderId) => new(
        orderId,
        Guid.CreateVersion7(),
        "diag",
        [new CheckoutLine(Guid.CreateVersion7(), 1, 1000m)],
        null,
        1000m,
        0m,
        1000m,
        "VND");

    private async Task<string> ProbeAsync(string how, Func<CheckoutRequested, Task> act)
    {
        var orderId = Guid.CreateVersion7();
        string did;

        try
        {
            await act(Checkout(orderId));
            did = how;
        }
        catch (Exception ex)
        {
            did = $"{how} threw {ex.GetType().Name}: {ex.Message}";
        }

        await Task.Delay(5000);

        List<string> found = [did];

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        foreach (string query in (string[])
                 [
                     "select count(*) from ordering.orders where id = @id",
                     "select count(*) from catalog.reservations where order_id = @id",
                     "select count(*) from payment.payments where order_id = @id",
                     "select count(*) from wolverine_core.order_saga",
                     "select count(*) from wolverine_core.wolverine_outgoing_envelopes",
                     "select count(*) from wolverine_core.wolverine_incoming_envelopes",
                     "select count(*) from wolverine_core.wolverine_dead_letters",
                 ])
        {
            found.Add(await ScalarAsync(connection, query, orderId));
        }

        return string.Join("; ", found);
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
