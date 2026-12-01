using System.Net.Http.Json;

namespace Shop.Modules.Catalog.Tests;

/// <summary>
/// The RabbitMQ management API, used by the tests to bind a queue to the event exchange and to read
/// what actually arrived - the same API Gate B uses (scripts/check-rabbitmq.sh).
/// </summary>
internal sealed class RabbitManagement(HttpClient http)
{
    private const string _vhost = "%2F";

    /// <summary>
    /// Declares a durable queue bound to <paramref name="exchange"/> and returns it. RabbitMQ 4
    /// refuses transient non-exclusive queues unless the feature is explicitly permitted.
    /// </summary>
    /// <param name="exchange">Exchange name, for example <c>shop.events</c>.</param>
    /// <param name="queueName">Queue name to declare.</param>
    /// <returns>The queue, ready to read from.</returns>
    internal async Task<RabbitQueue> BindQueueAsync(string exchange, string queueName)
    {
        using (HttpResponseMessage created = await http.PutAsJsonAsync(
                   $"/api/queues/{_vhost}/{queueName}",
                   new { durable = true, auto_delete = false, arguments = new { } }))
        {
            if (!created.IsSuccessStatusCode)
            {
                string body = await created.Content.ReadAsStringAsync();
                throw new HttpRequestException(
                    $"declaring queue {queueName} failed: {created.StatusCode} {body}");
            }
        }

        // Wolverine declares the exchange when the host starts, so the binding may have to wait.
        Exception? last = null;

        for (int attempt = 0; attempt < 30; attempt++)
        {
            using HttpResponseMessage bound = await http.PostAsJsonAsync(
                $"/api/bindings/{_vhost}/e/{exchange}/q/{queueName}",
                new { routing_key = string.Empty, arguments = new { } });

            if (bound.IsSuccessStatusCode)
            {
                return new RabbitQueue(http, queueName);
            }

            last = new HttpRequestException($"binding {queueName} to {exchange} failed: {bound.StatusCode}");
            await Task.Delay(500);
        }

        throw last ?? new InvalidOperationException($"could not bind {queueName} to {exchange}");
    }
}

/// <summary>One declared queue.</summary>
internal sealed class RabbitQueue(HttpClient http, string name)
{
    private const string _vhost = "%2F";

    /// <summary>Returns the next message payload, or <c>null</c> when nothing arrives in time.</summary>
    /// <param name="timeout">How long to wait.</param>
    internal async Task<string?> NextAsync(TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow.Add(timeout);

        while (DateTime.UtcNow < deadline)
        {
            using HttpResponseMessage response = await http.PostAsJsonAsync(
                $"/api/queues/{_vhost}/{name}/get",
                new { count = 10, ackmode = "ack_requeue_false", encoding = "auto" });

            response.EnsureSuccessStatusCode();

            List<RabbitMessage>? messages = await response.Content.ReadFromJsonAsync<List<RabbitMessage>>();

            if (messages is { Count: > 0 })
            {
                return messages[0].Payload;
            }

            await Task.Delay(250);
        }

        return null;
    }
}

internal sealed record RabbitMessage(string Payload);
