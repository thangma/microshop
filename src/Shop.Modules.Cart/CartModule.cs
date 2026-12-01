using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Modules;
using Shop.Messages.Cart;
using Shop.Messages.Ordering;
using Shop.Modules.Cart.Data;
using Shop.Modules.Cart.Endpoints;
using Shop.Modules.Cart.Handlers;
using Shop.Modules.Cart.Seed;
using Wolverine;
using Wolverine.EntityFrameworkCore;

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

        // Ordering consumes CheckoutRequested: shop.events, routing key cart.checkout-requested.
        options.PublishToShopEvents<CheckoutRequested>();

        // The cart reopens on a cancelled order and empties itself on a confirmed one, so it owns a
        // queue bound to the two order outcomes.
        options.ListenToShopEvents("cart", typeof(OrderConfirmed), typeof(OrderCancelled));
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => CartEndpoints.Map(endpoints);
}
