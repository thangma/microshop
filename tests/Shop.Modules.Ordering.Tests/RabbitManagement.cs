using System.Net.Http.Json;

namespace Shop.Modules.Ordering.Tests;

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
    /// <param name="routingKey">Binding key; <c>#</c> by default, which matches every routing key.</param>
    /// <returns>The queue, ready to read from.</returns>
    internal async Task<RabbitQueue> BindQueueAsync(string exchange, string queueName, string routingKey = "#")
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
                new { routing_key = routingKey, arguments = new { } });

            if (bound.IsSuccessStatusCode)
            {
                return new RabbitQueue(http, queueName);
            }

            last = new HttpRequestException($"binding {queueName} to {exchange} failed: {bound.StatusCode}");
            await Task.Delay(500);
        }

        throw last ?? new InvalidOperationException($"could not bind {queueName} to {exchange}");
    }

    /// <summary>
    /// What the broker holds right now, one line per queue. A flow that stalls in CI needs this: an
    /// unroutable message and a queue nobody consumes look the same from the HTTP side. A broker that
    /// is down is reported as down - the message of a failed assertion must never be replaced by the
    /// exception of the diagnosis it was trying to collect (S7 takes the broker away on purpose).
    /// </summary>
    internal async Task<string> DescribeQueuesAsync()
    {
        try
        {
            using HttpResponseMessage response = await http.GetAsync($"/api/queues/{_vhost}");

            response.EnsureSuccessStatusCode();

            List<RabbitQueueState>? queues = await response.Content.ReadFromJsonAsync<List<RabbitQueueState>>();

            return string.Join(
                "; ",
                (queues ?? [])
                    .OrderBy(queue => queue.Name)
                    .Select(queue => $"{queue.Name}: {queue.Consumers} consumer(s), {queue.Messages} message(s), {queue.MessagesReady} ready"));
        }
#pragma warning disable CA1031 // A diagnosis reports the outage instead of failing the assertion that asked for it.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return $"(broker unavailable: {ex.Message})";
        }
    }

    /// <summary>
    /// Waits until <paramref name="queueName"/> has a consumer again and returns how many it found.
    /// </summary>
    /// <remarks>
    /// Revoking the vhost permissions kills the application's channels, and its listeners come back on
    /// their own schedule - a message published in between sits in the queue, unconsumed, which from
    /// the HTTP side looks exactly like a message that was never delivered. S7 waits for this before
    /// it expects the order to move (docs/QUESTIONS.md Q17).
    /// </remarks>
    /// <param name="queueName">Queue to watch, for example <c>ordering</c>.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <returns>The consumer count of the last read, <c>0</c> when none appeared.</returns>
    internal async Task<int> WaitForConsumersAsync(string queueName, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow.Add(timeout);
        var consumers = 0;

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using HttpResponseMessage response = await http.GetAsync($"/api/queues/{_vhost}/{queueName}");

                if (response.IsSuccessStatusCode)
                {
                    RabbitQueueState? queue = await response.Content.ReadFromJsonAsync<RabbitQueueState>();
                    consumers = queue?.Consumers ?? 0;

                    if (consumers > 0)
                    {
                        return consumers;
                    }
                }
            }
#pragma warning disable CA1031 // Waiting out an outage is the point; the caller reports the count.
            catch (Exception)
#pragma warning restore CA1031
            {
                // The broker is still refusing the application: that is what the wait is for.
            }

            await Task.Delay(250);
        }

        return consumers;
    }

    /// <summary>
    /// Rewrites the permissions of <paramref name="user"/> on the vhost. Empty patterns deny everything,
    /// which is how S7 takes the broker away from the application while the broker itself stays up: a
    /// publish is then refused at the channel, exactly as it is when the broker is gone, and the outbox
    /// keeps the message until the permissions come back.
    /// </summary>
    /// <param name="user">Broker user of the application.</param>
    /// <param name="configure">Configure pattern, <c>.*</c> for full access.</param>
    /// <param name="write">Write pattern, <c>.*</c> for full access.</param>
    /// <param name="read">Read pattern, <c>.*</c> for full access.</param>
    /// <returns>A task.</returns>
    internal async Task SetPermissionsAsync(string user, string configure, string write, string read)
    {
        using HttpResponseMessage response = await http.PutAsJsonAsync(
            $"/api/permissions/{_vhost}/{user}",
            new { configure, write, read });

        if (!response.IsSuccessStatusCode)
        {
            string body = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException(
                $"setting the permissions of {user} failed: {response.StatusCode} {body}");
        }
    }

}

/// <summary>One declared queue.</summary>
internal sealed class RabbitQueue(HttpClient http, string name)
{
    private const string _vhost = "%2F";

    // The management API acks what it hands back, so a single GET can take more messages than the
    // caller asked for. They are buffered here instead of being thrown away.
    private readonly Queue<string> _buffer = new();

    /// <summary>Returns the next message payload, or <c>null</c> when nothing arrives in time.</summary>
    /// <param name="timeout">How long to wait.</param>
    internal async Task<string?> NextAsync(TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow.Add(timeout);

        while (true)
        {
            if (_buffer.Count > 0)
            {
                return _buffer.Dequeue();
            }

            if (DateTime.UtcNow >= deadline)
            {
                return null;
            }

            using HttpResponseMessage response = await http.PostAsJsonAsync(
                $"/api/queues/{_vhost}/{name}/get",
                new { count = 20, ackmode = "ack_requeue_false", encoding = "auto" });

            response.EnsureSuccessStatusCode();

            List<RabbitMessage>? messages = await response.Content.ReadFromJsonAsync<List<RabbitMessage>>();

            foreach (RabbitMessage message in messages ?? [])
            {
                _buffer.Enqueue(message.Payload);
            }

            if (_buffer.Count == 0)
            {
                await Task.Delay(250);
            }
        }
    }
}

internal sealed record RabbitMessage(string Payload);

internal sealed record RabbitQueueState(string Name, int Consumers, int Messages, int MessagesReady);
