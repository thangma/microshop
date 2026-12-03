namespace Shop.BuildingBlocks.Messaging;

/// <summary>
/// Wolverine transport and persistence settings. The PostgreSQL connection is the
/// <c>ConnectionStrings:Messaging</c> entry, the broker settings come from <c>Rabbit</c>.
/// </summary>
public sealed class MessagingOptions
{
    public const string SectionName = "Messaging";

    public const string ConnectionStringName = "Messaging";

    /// <summary>Connection used by the transactional outbox, the inbox and the saga storage.</summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Default schema holding Wolverine's tables. Created by deploy/postgres/init.</summary>
    public const string DefaultSchema = "wolverine_core";

    /// <summary>Schema holding Wolverine's tables. Created by deploy/postgres/init.</summary>
    public string Schema { get; set; } = DefaultSchema;

    /// <summary>Default exchange every integration event is published to.</summary>
    public const string DefaultExchange = "shop.events";

    /// <summary>Exchange all integration events are published to.</summary>
    public string Exchange { get; set; } = DefaultExchange;

    public RabbitOptions Rabbit { get; set; } = new();

    /// <summary>Creates exchanges, queues and bindings the application declares, on start.</summary>
    public bool AutoProvision { get; set; } = true;

    /// <summary>
    /// How many times a handler runs before its message is dead-lettered (docs/CONVENTIONS.md
    /// section 5: bounded backoff, then the dead-letter queue - never an endless retry).
    /// </summary>
    public int MaxHandlerAttempts { get; set; } = 3;

    /// <summary>First retry cooldown in seconds; every later retry doubles it.</summary>
    public int HandlerRetrySeconds { get; set; } = 2;

    /// <summary>Builds the AMQP URI RabbitMQ expects, escaping credentials and virtual host.</summary>
    public string BuildAmqpUri()
    {
        string host = string.IsNullOrWhiteSpace(Rabbit.Host) ? "localhost" : Rabbit.Host;
        int port = Rabbit.Port is > 0 and <= 65535 ? Rabbit.Port : 5672;
        string virtualHost = string.IsNullOrWhiteSpace(Rabbit.VirtualHost) ? "/" : Rabbit.VirtualHost;
        string path = virtualHost == "/" ? "/" : "/" + Uri.EscapeDataString(virtualHost);

        return $"amqp://{Uri.EscapeDataString(Rabbit.User)}:{Uri.EscapeDataString(Rabbit.Password)}@{host}:{port}{path}";
    }
}
