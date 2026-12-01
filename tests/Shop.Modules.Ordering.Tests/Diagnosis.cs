using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Npgsql;
using Shop.Messages.Cart;
using Xunit;

namespace Shop.Modules.Ordering.Tests;

/// <summary>TEMPORARY: probes the deadline columns the sweep reads. Deleted before the PR.</summary>
[Trait("Category", "Diagnosis")]
[Collection(OrderFlowGroup.Name)]
public sealed class Diagnosis(OrderFlowFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task WhatTheDeadlinesLookLike()
    {
        string sku = "diag-" + Guid.NewGuid().ToString("N")[..8];
        using HttpResponseMessage created = await fixture.Client.SendAsync(Admin(
            HttpMethod.Post,
            "/api/v1/catalog/products",
            $"{{\"sku\":\"{sku}\",\"name\":\"Diagnosis\",\"description\":\"d\",\"category\":\"c\",\"price\":40000,\"currency\":\"VND\",\"onHand\":5}}"));

        created.EnsureSuccessStatusCode();

        Guid productId = (await created.Content.ReadFromJsonAsync<Dictionary<string, object>>())!["id"] is string id
            ? Guid.Parse(id)
            : Guid.Empty;

        var customer = "diag-" + Guid.NewGuid().ToString("N")[..8];

        using (await fixture.Client.SendAsync(Admin(
            HttpMethod.Put,
            "/api/v1/cart/items",
            $"{{\"customerId\":\"{customer}\",\"productId\":\"{productId}\",\"quantity\":2}}")))
        {
        }

        using HttpResponseMessage checkout = await fixture.Client.SendAsync(Admin(
            HttpMethod.Post,
            "/api/v1/orders/checkout",
            $"{{\"customerId\":\"{customer}\"}}"));

        checkout.EnsureSuccessStatusCode();

        Guid orderId = Guid.Parse((await checkout.Content.ReadFromJsonAsync<Dictionary<string, object>>())!["orderId"] is string raw
            ? raw
            : Guid.Empty.ToString());

        await Task.Delay(6000);

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        List<string> probes = [];

        await Probe(connection, probes,
            "select status || ' / order_in=' || coalesce((order_deadline - now())::text, 'null') || ' / payment_in=' || coalesce((payment_deadline - now())::text, 'null') from ordering.orders where id = @id",
            orderId);

        await Probe(connection, probes,
            "select count(*)::text || ' pending rows, ' || count(*) filter (where payment_deadline is not null)::text || ' with a payment deadline, ' || count(*) filter (where order_deadline <= now() or payment_deadline <= now())::text || ' due' from ordering.orders where status = 'Pending'");

        await Probe(connection, probes,
            "select count(*)::text || ' reservation(s) ' || coalesce(string_agg(state, ','), '') from catalog.reservations where order_id = @id",
            orderId);

        Assert.Fail(string.Join(" ; ", probes));
    }

    private static async Task Probe(
        NpgsqlConnection connection,
        List<string> probes,
        string sql,
        Guid? id = null)
    {
        await using var command = new NpgsqlCommand(sql, connection);

        if (id is not null)
        {
            command.Parameters.AddWithValue("id", id.Value);
        }

        try
        {
            object? value = await command.ExecuteScalarAsync();

            probes.Add($"[{sql[..Math.Min(60, sql.Length)]}] => {Convert.ToString(value, CultureInfo.InvariantCulture)}");
        }
#pragma warning disable CA1031 // A diagnosis test reports the failure instead of throwing.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            probes.Add($"[{sql[..Math.Min(60, sql.Length)]}] => {ex.Message}");
        }
    }

    private static HttpRequestMessage Admin(HttpMethod method, string path, string body)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

        request.Headers.Add("X-Test-Roles", "admin");

        return request;
    }

    private static HttpRequestMessage Admin(HttpMethod method, string path) => Admin(method, path, string.Empty);
}
