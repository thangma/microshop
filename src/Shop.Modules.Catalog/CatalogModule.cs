using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Modules;
using Shop.Messages.Catalog;
using Shop.Messages.Ordering;
using Shop.Modules.Catalog.Caching;
using Shop.Modules.Catalog.Data;
using Shop.Modules.Catalog.Endpoints;
using Shop.Modules.Catalog.Handlers;
using Shop.Modules.Catalog.PublicApi;
using Shop.Modules.Catalog.Queries;
using Shop.Modules.Catalog.Seed;
using StackExchange.Redis;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Shop.Modules.Catalog;

/// <summary>The Catalog module: persistence, endpoints and the read cache.</summary>
public sealed class CatalogModule : IShopModule
{
    /// <inheritdoc />
    public string Name => CatalogDbContext.Schema;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        string connectionString = configuration.GetConnectionString("Catalog") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Catalog is required: each module owns its connection (CONVENTIONS section 6).");
        }

        // The Wolverine integration is what turns "change a row and publish an event" into one
        // transaction: the outbox rows are written through this DbContext (CONVENTIONS section 5).
        services.AddDbContextWithWolverineIntegration<CatalogDbContext>(
            options => options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations", CatalogDbContext.Schema)),
            wolverineDatabaseSchema: MessagingOptions.DefaultSchema);
        services.AddScoped<IModuleMigrations, CatalogMigrations>();
        services.AddScoped<IModuleSeeder, CatalogSeeder>();
        services.AddScoped<ICatalogQueries, CatalogQueries>();

        string redis = configuration.GetConnectionString("Redis") ?? configuration["Redis:ConnectionString"] ?? string.Empty;

        if (string.IsNullOrWhiteSpace(redis))
        {
            services.AddSingleton<IProductCache, PassThroughProductCache>();

            return;
        }

        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var options = ConfigurationOptions.Parse(redis);

            // The cache must never take the API down: reads just miss while Redis is unreachable.
            options.AbortOnConnectFail = false;

            return ConnectionMultiplexer.Connect(options);
        });
        services.AddSingleton<IProductCache, RedisProductCache>();
    }

    /// <inheritdoc />
    public void ConfigureMessaging(WolverineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // The handlers live in this assembly, not in the host that composes it.
        options.Discovery.IncludeAssembly(typeof(CatalogWriteHandler).Assembly);

        // What Catalog publishes: product events for Search and Recommendation, stock events for
        // Ordering. Each message gets its own routing key on shop.events (docs/CONTRACTS.md 1).
        options.PublishToShopEvents<ProductUpserted>();
        options.PublishToShopEvents<ProductDeleted>();
        options.PublishToShopEvents<StockReserved>();
        options.PublishToShopEvents<StockReservationFailed>();
        options.PublishToShopEvents<StockReleased>();

        // The commands this module receives are declared here as well: routing is a producer-side
        // decision in Wolverine, and a message with no rule never leaves the sending process (the
        // saga would sit on Pending forever). The key comes from the command's own namespace.
        options.PublishToShopEvents<ReserveStock>();
        options.PublishToShopEvents<ReleaseStock>();

        // What Catalog consumes: the stock commands and the confirmation that commits a reservation.
        options.ListenToShopEvents(
            "catalog",
            typeof(ReserveStock),
            typeof(ReleaseStock),
            typeof(OrderConfirmed));
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        CatalogEndpoints.Map(endpoints);
    }
}
