using Wolverine;
using Wolverine.RabbitMQ;

namespace Shop.BuildingBlocks.Messaging;

/// <summary>
/// The routing conventions of <c>shop.events</c> (docs/CONTRACTS.md section 1): a topic exchange
/// where every message gets the routing key <c>&lt;owner&gt;.&lt;message-kebab&gt;</c>, derived from
/// the message's namespace, and every consumer owns one queue bound to the keys it handles. Nobody
/// binds a wildcard in application code, so a queue never receives a message its module cannot read.
/// </summary>
public static class MessagingConventions
{
    /// <summary>Routing key of a message, for example <c>catalog.stock-reserved</c>.</summary>
    /// <typeparam name="TMessage">Message type.</typeparam>
    /// <returns>The routing key.</returns>
    public static string RoutingKey<TMessage>() => RoutingKey(typeof(TMessage));

    /// <summary>Routing key of a message: its namespace's area plus its own kebab-cased name.</summary>
    /// <param name="messageType">Message type.</param>
    /// <returns>The routing key.</returns>
    public static string RoutingKey(Type messageType)
    {
        ArgumentNullException.ThrowIfNull(messageType);

        string area = messageType.Namespace?.Split('.').LastOrDefault() ?? "shop";

        return $"{Kebab(area)}.{Kebab(messageType.Name)}";
    }

    /// <summary>Publishes one message type to <c>shop.events</c> under its own routing key.</summary>
    /// <typeparam name="TMessage">Message type.</typeparam>
    /// <param name="options">Wolverine options, usually from a module's <c>ConfigureMessaging</c>.</param>
    public static void PublishToShopEvents<TMessage>(this WolverineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.Publish(publishing =>
        {
            publishing.Message<TMessage>();
            publishing.ToRabbitRoutingKey(
                MessagingOptions.DefaultExchange,
                RoutingKey<TMessage>(),
                exchange => exchange.ExchangeType = ExchangeType.Topic);
        });
    }

    /// <summary>
    /// Declares the module's own queue and binds it to the routing keys of the messages it handles.
    /// One queue per consumer, exactly as docs/CONTRACTS.md section 1 describes.
    /// </summary>
    /// <param name="options">Wolverine options.</param>
    /// <param name="queueName">Queue name, for example <c>catalog</c>.</param>
    /// <param name="messageTypes">The messages this queue must receive.</param>
    /// <returns>The listener, for further configuration.</returns>
    public static RabbitMqListenerConfiguration ListenToShopEvents(
        this WolverineOptions options,
        string queueName,
        params Type[] messageTypes)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(messageTypes);

        return options.ListenToRabbitQueue(queueName, queue =>
        {
            foreach (Type messageType in messageTypes)
            {
                queue.BindExchange(MessagingOptions.DefaultExchange, RoutingKey(messageType));
            }
        });
    }

    private static string Kebab(string value) =>
        string.Concat(value.Select((character, index) =>
            char.IsUpper(character) && index > 0
                ? "-" + char.ToLowerInvariant(character)
                : char.ToLowerInvariant(character).ToString()));
}
