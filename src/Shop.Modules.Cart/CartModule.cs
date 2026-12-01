using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Modules;
using Shop.Messages.Cart;
using Shop.Modules.Cart.Data;
using Shop.Modules.Cart.Endpoints;
using Shop.Modules.Cart.Handlers;
using Shop.Modules.Cart.Seed;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.RabbitMQ;

namespace Shop.Modules.Cart;

/// <summary>The Cart module: carts, lines and the discount codes a cart may apply.</summary>
public sealed class CartModule : IShopModule
{
    /// <inheritdoc />
    public string Name => CartDbContext.Schema;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        string connectionString = configuration.GetConnectionString("Cart") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Cart is required: each module owns its connection (CONVENTIONS section 6).");
        }

        // Checkout publishes CheckoutRequested, so the cart row, its idempotency key and the message
        // commit together through the Wolverine outbox (CONVENTIONS section 5).
        services.AddDbContextWithWolverineIntegration<CartDbContext>(
            options => options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations", CartDbContext.Schema)),
            wolverineDatabaseSchema: MessagingOptions.DefaultSchema);
        services.AddScoped<IModuleMigrations, CartMigrations>();
        services.AddScoped<IModuleSeeder, CartSeeder>();
    }

    /// <inheritdoc />
    public void ConfigureMessaging(WolverineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // The checkout handler lives in this assembly, not in the host that composes it.
        options.Discovery.IncludeAssembly(typeof(CheckoutHandler).Assembly);

        // Ordering consumes CheckoutRequested from the shared exchange.
        options.Publish(publishing =>
        {
            publishing.Message<CheckoutRequested>();
            publishing.ToRabbitExchange(MessagingOptions.DefaultExchange);
        });
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => CartEndpoints.Map(endpoints);
}
