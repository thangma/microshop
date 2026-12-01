using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shop.Messages.Cart;
using Shop.Modules.Ordering.Data;
using Wolverine.Runtime;
using Xunit;

namespace Shop.Modules.Ordering.Tests;

/// <summary>TEMPORARY: reports which handler chains ran for a checkout, then fails with it.</summary>
[Trait("Category", "Integration")]
[Collection(OrderFlowGroup.Name)]
public sealed class Diagnosis(OrderFlowFixture fixture)
{
    [Fact]
    public async Task WhatAHandledCheckoutLeavesBehind()
    {
        var orderId = Guid.CreateVersion7();
        var checkout = new CheckoutRequested(
            orderId,
            Guid.CreateVersion7(),
            "diag",
            [new CheckoutLine(Guid.CreateVersion7(), 1, 1000m)],
            null,
            1000m,
            0m,
            1000m,
            "VND");

        string invoked;

        try
        {
            await fixture.Bus.PublishAsync(checkout);
            invoked = "published";
        }
        catch (Exception ex)
        {
            invoked = $"publish threw {ex.GetType().Name}: {ex.Message}";
        }

        await Task.Delay(5000);

        int orders;
        bool mine;

        using (AsyncServiceScope scope = fixture.Services.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            orders = await db.Orders.CountAsync();
            mine = await db.Orders.AnyAsync(order => order.Id == orderId);
        }

        List<string> found = [invoked, $"orders={orders}", $"mine={mine}"];

        object runtime = fixture.Services.GetRequiredService<IWolverineRuntime>();
        object? graph = runtime.GetType().GetProperty("Handlers")?.GetValue(runtime);
        MethodInfo? chainFor = graph?.GetType().GetMethod("ChainFor", [typeof(Type)]);

        if (graph is null)
        {
            found.Add("no handler graph");
        }


        foreach (Type type in (Type[])[typeof(CheckoutRequested), typeof(Shop.Messages.Ordering.OrderConfirmed), typeof(Shop.Messages.Catalog.ReserveStock)])
        {
            object? chain = chainFor?.Invoke(graph, [type]);

            found.Add($"{type.Name}: {(chain is null ? "no chain" : "chain")}");
        }

        System.Reflection.PropertyInfo? chains = graph?.GetType().GetProperty("Chains");

        if (chains?.GetValue(graph) is System.Collections.IEnumerable each)
        {
            List<string> names = [];

            foreach (object? chain in each)
            {
                names.Add(chain?.GetType().GetProperty("MessageType")?.GetValue(chain) is Type message
                    ? message.Name
                    : chain?.GetType().Name ?? "?");
            }

            found.Add($"chains: {string.Join(", ", names)}");
        }

        await using (var connection = new NpgsqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();

            foreach (string query in (string[])
                     [
                         "select count(*) from catalog.reservations where order_id = @id",
                         "select count(*) from payment.payments where order_id = @id",
                         "select count(*) from ordering.order_lines where order_id = @id",
                     ])
            {
                found.Add(await ScalarAsync(connection, query, orderId));
            }

            await using (var tables = new NpgsqlCommand(
                             "select table_schema || '.' || table_name from information_schema.tables where table_schema = 'wolverine_core' order by table_name",
                             connection))
            {
                await using NpgsqlDataReader reader = await tables.ExecuteReaderAsync();
                List<string> names = [];

                while (await reader.ReadAsync())
                {
                    names.Add(reader.GetString(0));
                }

                found.Add($"wolverine_core tables: {string.Join(", ", names)}");
            }
        }

        Assert.Fail(string.Join("; ", found));
    }

    private static async Task<string> ScalarAsync(NpgsqlConnection connection, string query, Guid orderId)
    {
        try
        {
            await using var command = new NpgsqlCommand(query, connection);
            command.Parameters.AddWithValue("id", orderId);
            object? value = await command.ExecuteScalarAsync();

            return $"{query} -> {value ?? 0}";
        }
        catch (Exception ex)
        {
            return $"{query} -> {ex.GetType().Name}: {ex.Message}";
        }
    }
}
