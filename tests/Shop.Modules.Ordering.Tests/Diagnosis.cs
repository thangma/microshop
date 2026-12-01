using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shop.Messages.Cart;
using Shop.Modules.Ordering.Data;
using Wolverine;
using Xunit;

namespace Shop.Modules.Ordering.Tests;

/// <summary>TEMPORARY: reports what a handled checkout leaves behind, then fails with it.</summary>
[Trait("Category", "Integration")]
[Collection(OrderFlowGroup.Name)]
public sealed class Diagnosis(OrderFlowFixture fixture)
{
    [Fact]
    public async Task WhatAHandledCheckoutLeavesBehind()
    {
        Guid orderId = Guid.CreateVersion7();
        CheckoutRequested checkout = new(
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
            await fixture.Bus.InvokeAsync(checkout);
            invoked = "invoked";
        }
        catch (Exception ex)
        {
            invoked = $"threw {ex.GetType().Name}: {ex.Message}";
        }

        using (AsyncServiceScope scope = fixture.Services.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            int orders = await db.Orders.CountAsync();
            bool mine = await db.Orders.AnyAsync(order => order.Id == orderId);

            await using var connection = new NpgsqlConnection(fixture.ConnectionString);
            await connection.OpenAsync();

            await using var command = new NpgsqlCommand("select message_type, exception_message, exception_type from wolverine_core.wolverine_dead_letters", connection);
            var dead = new List<string>();

            try
            {
                await using var reader = await command.ExecuteReaderAsync();

                while (await reader.ReadAsync())
                {
                    dead.Add($"{reader.GetString(0)} {reader.GetString(2)} {reader.GetString(1)}");
                }
            }
            catch (Exception ex)
            {
                dead.Add($"dead-letter read failed: {ex.GetType().Name} {ex.Message}");
            }

            Assert.Fail($"invoke: {invoked}; orders={orders} mine={mine}; dead={string.Join(" || ", dead)}");
        }
    }
}
