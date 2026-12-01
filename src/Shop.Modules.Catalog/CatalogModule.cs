using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Catalog.Caching;
using Shop.Modules.Catalog.Data;
using Shop.Modules.Catalog.Endpoints;
using StackExchange.Redis;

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

        services.AddDbContext<CatalogDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations", CatalogDbContext.Schema)));
        services.AddScoped<IModuleMigrations, CatalogMigrations>();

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
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        CatalogEndpoints.Map(endpoints);
    }
}
