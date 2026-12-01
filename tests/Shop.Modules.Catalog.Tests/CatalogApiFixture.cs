using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Catalog.Caching;
using Testcontainers.PostgreSql;
using Xunit;

namespace Shop.Modules.Catalog.Tests;

/// <summary>
/// Hosts the Catalog module against a throwaway PostgreSQL container (CONVENTIONS section 10):
/// real migrations, real endpoints, test authentication instead of Keycloak.
/// </summary>
public sealed class CatalogApiFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _postgres;

    private WebApplication? _app;

    public HttpClient Client { get; private set; } = null!;

    internal RecordingProductCache Cache { get; } = new();

    public async Task InitializeAsync()
    {
        // Container defaults for the throwaway database: no credential literal belongs in a
        // tracked file (docs/QUESTIONS.md Q4), and the container only listens on a random port.
        _postgres = new PostgreSqlBuilder("pgvector/pgvector:0.8.7-pg17")
            .WithDatabase("shop")
            .Build();

        await _postgres.StartAsync();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = _postgres.GetConnectionString(),
        });

        builder.Services.AddProblemDetails();
        builder.Services
            .AddAuthentication(TestAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                TestAuthenticationHandler.SchemeName,
                _ => { });
        builder.Services.AddAuthorizationBuilder().AddShopPolicies();
        builder.Services.AddCatalogModule(builder.Configuration);
        builder.Services.AddSingleton<IProductCache>(Cache);

        _app = builder.Build();
        _app.UseShopProblemDetails();
        _app.MapCatalogEndpoints();

        await _app.StartAsync();

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            // The real migrator, so the hand-written migration is proven here rather than in Phase 3.
            IModuleMigrations migrations = scope.ServiceProvider.GetRequiredService<IModuleMigrations>();

            await migrations.ApplyAsync(CancellationToken.None);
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
