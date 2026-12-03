using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.Postgresql;
using Wolverine.RabbitMQ;

namespace Shop.BuildingBlocks.Messaging;

/// <summary>Wolverine over RabbitMQ with the PostgreSQL transactional outbox and inbox.</summary>
public static class MessagingExtensions
{
    /// <summary>
    /// Registers Wolverine with RabbitMQ as the transport and PostgreSQL as the message store.
    /// Options are bound and validated on start so a misconfigured host fails immediately
    /// instead of losing messages later.
    /// </summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="configuration">The host configuration.</param>
    /// <param name="configure">
    /// Optional hook the host uses to let its modules register what they publish and where their
    /// handlers live, without BuildingBlocks knowing any message type.
    /// </param>
    public static IServiceCollection AddShopMessaging(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<WolverineOptions>? configure = null,
        bool entityFrameworkTransactions = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<MessagingOptions>()
            .Configure(options =>
            {
                // The outbox connection is a connection string and the broker settings are their own
                // top-level section (docs/INFRA.md section 3), not nested under Messaging.
                options.ConnectionString = configuration.GetConnectionString(MessagingOptions.ConnectionStringName)
                    ?? string.Empty;
                configuration.GetSection(RabbitOptions.SectionName).Bind(options.Rabbit);
            })
            .Bind(configuration.GetSection(MessagingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<MessagingOptions>, MessagingOptionsValidator>();

        MessagingOptions messaging = configuration.GetSection(MessagingOptions.SectionName).Get<MessagingOptions>()
            ?? new MessagingOptions();
        messaging.ConnectionString = configuration.GetConnectionString(MessagingOptions.ConnectionStringName)
            ?? string.Empty;
        configuration.GetSection(RabbitOptions.SectionName).Bind(messaging.Rabbit);

        services.AddWolverine(options =>
        {
            options.UseRabbitMq(new Uri(messaging.BuildAmqpUri()))
                // The exchange belongs to the topology, not to the first publisher: a consumer-only host
                // (Search, Recommendation) that starts before Core would otherwise declare it as a
                // fanout while binding its queue, and the next publisher fails with PRECONDITION_FAILED
                // (docs/PROGRESS.md P6.1).
                .DeclareExchange(MessagingOptions.DefaultExchange, exchange =>
                {
                    exchange.ExchangeType = ExchangeType.Topic;
                    exchange.IsDurable = true;
                })
                .AutoProvision();

            options.PersistMessagesWithPostgresql(messaging.ConnectionString, messaging.Schema);

            // One node per environment locally: no leader election traffic against the dev broker.
            options.Durability.Mode = DurabilityMode.Solo;

            // A handler's state change and its outgoing messages commit together (CONVENTIONS 5). A
            // host with no DbContext at all - Search, whose only state is an index it writes directly -
            // has nothing to enlist in that transaction, so it turns the middleware off instead of
            // paying for a chain it cannot use (docs/QUESTIONS.md Q23).
            if (entityFrameworkTransactions)
            {
                options.UseEntityFrameworkCoreTransactions();
            }

            // One chain, one transaction and one error policy per handler type. The 6.x default folds
            // every handler of a message into one logical handler, which cannot hold a saga and a plain
            // handler for the same message (CheckoutRequested starts the order saga and creates the
            // order row), and it is the mode Wolverine 7 removes.
            options.MultipleHandlerBehavior = MultipleHandlerBehavior.Separated;

            // Bounded retries with exponential backoff, then the dead-letter queue (docs/CONVENTIONS.md
            // section 5). Without a rule here the bound is Wolverine's default, which is a framework
            // detail; this makes it configuration, validated on start, and documented in the runbook.
            options.UseBoundedRetries(messaging.MaxHandlerAttempts, TimeSpan.FromSeconds(messaging.HandlerRetrySeconds));

            configure?.Invoke(options);
        });

        return services;
    }
}
