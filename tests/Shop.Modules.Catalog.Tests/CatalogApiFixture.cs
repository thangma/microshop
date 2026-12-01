using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using JasperFx;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Catalog.Caching;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Wolverine;
using Xunit;

namespace Shop.Modules.Catalog.Tests;

/// <summary>
/// Hosts the Catalog module the way Shop.Core does - Wolverine, the EF Core outbox, the real
/// endpoints - against a throwaway PostgreSQL and RabbitMQ container (CONVENTIONS section 10).
/// </summary>
public sealed class CatalogApiFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _postgres;

    private RabbitMqContainer? _rabbitmq;

    private WebApplication? _app;

    public HttpClient Client { get; private set; } = null!;

    public IMessageBus Bus { get; private set; } = null!;

    /// <summary>The host's service provider, for tests that resolve module services directly.</summary>
    internal IServiceProvider Services => _app!.Services;

    internal RecordingProductCache Cache { get; } = new();

    internal RabbitManagement Rabbit { get; private set; } = null!;

    internal RecordingLogs Logs { get; } = new();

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
        builder.Environment.EnvironmentName = Environments.Development;
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(Logs);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = _postgres.GetConnectionString(),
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
            // The test host owns a throwaway database, so let Wolverine create its own tables.
            options.AutoBuildMessageStorageOnStartup = AutoCreate.CreateOrUpdate;

            // Same composition as ShopHost, plus the test-only rollback handler.
            new CatalogModule().ConfigureMessaging(options);
            options.Discovery.IncludeAssembly(typeof(ForceRollbackHandler).Assembly);
        });
        builder.Services.AddCatalogModule(builder.Configuration);
        builder.Services.AddSingleton<IProductCache>(Cache);

        _app = builder.Build();
        _app.UseShopProblemDetails();
        _app.MapCatalogEndpoints();

        await _app.StartAsync();
        Bus = _app.Services.GetRequiredService<IMessageBus>();

        using (IServiceScope scope = _app.Services.CreateScope())
        {
            // The real migrator, so the hand-written migration is proven here rather than in Phase 3.
            IModuleMigrations migrations = scope.ServiceProvider.GetRequiredService<IModuleMigrations>();

            await migrations.ApplyAsync(CancellationToken.None);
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

/// <summary>One host for every test class that needs the Catalog API.</summary>
[CollectionDefinition(Name)]
public sealed class CatalogApiGroup : ICollectionFixture<CatalogApiFixture>
{
    /// <summary>Collection name.</summary>
    public const string Name = "catalog-api";
}
