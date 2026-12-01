using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Cart.Data;
using Shop.Modules.Cart.Endpoints;
using Shop.Modules.Cart.Seed;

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

        // Checkout (P3.2) publishes through the outbox, so the DbContext joins the Wolverine
        // integration then; a cart that cannot check out yet needs no outbox tables.
        services.AddDbContext<CartDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations", CartDbContext.Schema)));
        services.AddScoped<IModuleMigrations, CartMigrations>();
        services.AddScoped<IModuleSeeder, CartSeeder>();
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => CartEndpoints.Map(endpoints);
}
