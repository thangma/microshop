using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using JasperFx;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Catalog.PublicApi;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Wolverine;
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

    private RabbitMqContainer? _rabbitmq;

    private WebApplication? _app;

    public HttpClient Client { get; private set; } = null!;

    internal StubCatalogQueries Catalog { get; } = new();

    internal IMessageBus Bus { get; private set; } = null!;

    internal RabbitManagement Rabbit { get; private set; } = null!;

    internal IServiceProvider Services => _app!.Services;

    public async Task InitializeAsync()
    {
        _postgres = new PostgreSqlBuilder("pgvector/pgvector:0.8.7-pg17")
            .WithDatabase("shop")
            .Build();
        await _postgres.StartAsync();

        _rabbitmq = new RabbitMqBuilder("rabbitmq:4.4.1-management")
            .WithPortBinding(15672, true)
            .Build();
        await _rabbitmq.StartAsync();

        // The container hands out its own credentials; nothing is written down here.
        Uri amqp = new(_rabbitmq.GetConnectionString());
        string[] credentials = amqp.UserInfo.Split(':');

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Cart"] = _postgres.GetConnectionString(),
            ["ConnectionStrings:Messaging"] = _postgres.GetConnectionString(),
            ["Messaging:Exchange"] = MessagingOptions.DefaultExchange,
            ["Rabbit:Host"] = amqp.Host,
            ["Rabbit:Port"] = amqp.Port.ToString(CultureInfo.InvariantCulture),
            ["Rabbit:VirtualHost"] = "/",
            ["Rabbit:User"] = credentials[0],
            ["Rabbit:Password"] = credentials[1],
        });

        builder.Services.AddProblemDetails();
        builder.Services
            .AddAuthentication(TestAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                TestAuthenticationHandler.SchemeName,
                _ => { });
        builder.Services.AddAuthorizationBuilder().AddShopPolicies();
        builder.Services.AddShopMessaging(builder.Configuration, options =>
        {
            // The test database is throwaway, so let Wolverine create its own tables.
            options.AutoBuildMessageStorageOnStartup = AutoCreate.CreateOrUpdate;

            // Same composition as ShopHost.
            new CartModule().ConfigureMessaging(options);
        });
        builder.Services.AddCartModule(builder.Configuration);
        builder.Services.AddSingleton<ICatalogQueries>(Catalog);

        _app = builder.Build();
        _app.UseShopProblemDetails();
        _app.MapCartEndpoints();

        await _app.StartAsync();
        Bus = _app.Services.GetRequiredService<IMessageBus>();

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

        HttpClient management = new()
        {
            BaseAddress = new Uri(
                $"http://{_rabbitmq.Hostname}:{_rabbitmq.GetMappedPublicPort(15672)}",
                UriKind.Absolute),
        };
        management.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials[0]}:{credentials[1]}")));

        Rabbit = new RabbitManagement(management);
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        if (_rabbitmq is not null)
        {
            await _rabbitmq.DisposeAsync();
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
