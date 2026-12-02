using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Modules;
using Shop.Messages.Cart;
using Shop.Messages.Catalog;
using Shop.Messages.Ordering;
using Shop.Messages.Payment;
using Shop.Modules.Ordering.Data;
using Shop.Modules.Ordering.Endpoints;
using Shop.Modules.Ordering.Sagas;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Shop.Modules.Ordering;

/// <summary>The Ordering module: the order aggregate and the saga that drives it.</summary>
public sealed class OrderingModule : IShopModule
{
    /// <summary>The local queue the saga's own timers come back on; it never reaches the broker.</summary>
    private const string _timerQueue = "ordering-timers";

    /// <inheritdoc />
    public string Name => OrderingDbContext.Schema;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        string connectionString = configuration.GetConnectionString("Ordering") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Ordering is required: each module owns its connection (CONVENTIONS section 6).");
        }

        services.AddOptions<OrderingOptions>()
            .Bind(configuration.GetSection(OrderingOptions.SectionName))
            .Validate(
                options => options.Validate().Count == 0,
                "Ordering:PaymentTimeoutSeconds and Ordering:SagaTimeoutSeconds must be positive and the saga timeout must be the larger one.")
            .ValidateOnStart();

        // The saga takes the bound instance, not IOptions: the deadlines it writes must be the
        // configured ones, and an unregistered concrete type resolves to a default instance instead
        // (which is how the timeouts silently stayed at 120 s and 300 s while the tests asked for 3 s).
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<OrderingOptions>>().Value);

        // The saga state, the order row and the outgoing messages share one transaction: the saga
        // store is the same PostgreSQL database as the module's schema.
        services.AddDbContextWithWolverineIntegration<OrderingDbContext>(
            options => options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations", OrderingDbContext.Schema)),
            wolverineDatabaseSchema: MessagingOptions.DefaultSchema);
        services.AddScoped<IOrderStore, OrderStore>();
        services.AddHostedService<OrderDeadlineSweeper>();
        services.AddScoped<IModuleMigrations, OrderingMigrations>();
    }

    /// <inheritdoc />
    public void ConfigureMessaging(WolverineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.Discovery.IncludeAssembly(typeof(Sagas.Order).Assembly);

        options.PublishToShopEvents<OrderConfirmed>();
        options.PublishToShopEvents<OrderCancelled>();

        // The two commands that leave this process: Payment runs in its own container, so nothing here
        // has a handler for them and Wolverine needs to be told where they go - a message without a
        // route is dropped with a log line nobody reads, which is how every checkout sat in `Pending`
        // while the same flow passed in the tests, where Payment's handlers live in the same host
        // (docs/QUESTIONS.md Q21).
        options.PublishToShopEvents<AuthorizePayment>();
        options.PublishToShopEvents<VoidPayment>();

        // The two timers of the saga never leave this process, so they are routed to the local queue:
        // a message with no route is scheduled and then dropped, which is a silent way to lose the
        // deadline an order is waiting on.
        options.Publish(publishing =>
        {
            publishing.Message<OrderSagaTimeout>().ToLocalQueue(_timerQueue);
            publishing.Message<OrderPaymentTimeout>().ToLocalQueue(_timerQueue);
        });

        // Everything that moves an order forward: the checkout, the stock answers, the payment answers
        // and the releases. Exactly the keys this module handles - the two order outcomes it publishes
        // are not bound back, because the saga already wrote the status when it published them.
        options.ListenToShopEvents(
            "ordering",
            typeof(CheckoutRequested),
            typeof(StockReserved),
            typeof(StockReservationFailed),
            typeof(StockReleased),
            typeof(PaymentAuthorized),
            typeof(PaymentFailed));
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        OrderEndpoints.Map(endpoints);
    }
}
