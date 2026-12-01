using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Catalog.PublicApi;
using Testcontainers.PostgreSql;
using Xunit;

namespace Shop.Modules.Cart.Tests;

/// <summary>
/// Hosts the Cart module the way Shop.Core does - real endpoints, the real migrator, the real
/// PostgreSQL dialect - against a throwaway container (CONVENTIONS section 10). Catalog is replaced
/// by <see cref="StubCatalogQueries"/>, because Cart only ever sees its query interface.
/// </summary>
public sealed class CartApiFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _postgres;

    private WebApplication? _app;

    public HttpClient Client { get; private set; } = null!;

    internal StubCatalogQueries Catalog { get; } = new();

    internal IServiceProvider Services => _app!.Services;

    public async Task InitializeAsync()
    {
        _postgres = new PostgreSqlBuilder("pgvector/pgvector:0.8.7-pg17")
            .WithDatabase("shop")
            .Build();
        await _postgres.StartAsync();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Cart"] = _postgres.GetConnectionString(),
        });

        builder.Services.AddProblemDetails();
        builder.Services
            .AddAuthentication(TestAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                TestAuthenticationHandler.SchemeName,
                _ => { });
        builder.Services.AddAuthorizationBuilder().AddShopPolicies();
        builder.Services.AddCartModule(builder.Configuration);
        builder.Services.AddSingleton<ICatalogQueries>(Catalog);

        _app = builder.Build();
        _app.UseShopProblemDetails();
        _app.MapCartEndpoints();

        await _app.StartAsync();

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            // The real migrator and the real seeder, so the hand-written migration and the two
            // discount codes are proven here rather than in Phase 5.
            foreach (IModuleMigrations migrations in scope.ServiceProvider.GetServices<IModuleMigrations>())
            {
                await migrations.ApplyAsync(CancellationToken.None);
            }

            foreach (IModuleSeeder seeder in scope.ServiceProvider.GetServices<IModuleSeeder>())
            {
                await seeder.SeedAsync(CancellationToken.None);
            }
        }

        Client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }
    }
}

/// <summary>One host for every Cart test class.</summary>
[CollectionDefinition(Name)]
public sealed class CartApiGroup : ICollectionFixture<CartApiFixture>
{
    /// <summary>Collection name.</summary>
    public const string Name = "cart-api";
}
