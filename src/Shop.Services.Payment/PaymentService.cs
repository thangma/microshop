using Microsoft.EntityFrameworkCore;
using Shop.BuildingBlocks.Messaging;
using Shop.Messages.Payment;
using Shop.Services.Payment.Data;
using Shop.Services.Payment.Endpoints;
using Shop.Services.Payment.Handlers;
using Shop.Services.Payment.Mock;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Shop.Services.Payment;

/// <summary>
/// Composition of the Payment service, in one place so the host, the Docker image and the
/// integration tests build exactly the same process.
/// </summary>
public static class PaymentService
{
    /// <summary>The Wolverine schema of this service; <c>deploy/postgres/init/01-init.sh</c> creates it.</summary>
    public const string MessagingSchema = PaymentDbContext.MessagingSchema;

    /// <summary>Registers persistence, the mock behavior store and the endpoints' dependencies.</summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddPaymentService(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        string connectionString = configuration.GetConnectionString("Payment") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Payment is required: the service owns its schema (docs/ARCHITECTURE.md section 5).");
        }

        services.AddDbContextWithWolverineIntegration<PaymentDbContext>(
            options => options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations", PaymentDbContext.Schema)),
            wolverineDatabaseSchema: MessagingSchema);
        services.AddSingleton<MockPaymentBehaviorStore>();

        return services;
    }

    /// <summary>What the service publishes and consumes.</summary>
    /// <param name="options">Wolverine options.</param>
    public static void ConfigureMessaging(WolverineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.Discovery.IncludeAssembly(typeof(PaymentHandler).Assembly);

        options.PublishToShopEvents<PaymentAuthorized>();
        options.PublishToShopEvents<PaymentFailed>();

        // The payment commands are routed by the service that answers them (see CatalogModule).
        options.PublishToShopEvents<AuthorizePayment>();
        options.PublishToShopEvents<VoidPayment>();

        options.ListenToShopEvents(
            "payment",
            typeof(AuthorizePayment),
            typeof(VoidPayment));
    }

    /// <summary>Maps the endpoints of <c>docs/CONTRACTS.md</c> section 2.</summary>
    /// <param name="endpoints">The application's endpoint builder.</param>
    public static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        PaymentEndpoints.Map(endpoints);
    }

    /// <summary>Creates the schema and tables this service owns. Idempotent, so start-up can run it.</summary>
    /// <param name="services">The built application's service provider.</param>
    /// <returns>A task that completes when the database is up to date.</returns>
    public static async Task MigrateAsync(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        await using AsyncServiceScope scope = services.CreateAsyncScope();
        PaymentDbContext db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();

        await db.Database.MigrateAsync().ConfigureAwait(false);
    }
}
