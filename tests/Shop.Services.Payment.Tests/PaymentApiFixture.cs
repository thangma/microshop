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
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Wolverine;
using Xunit;

namespace Shop.Services.Payment.Tests;

/// <summary>
/// Hosts the Payment service the way the container does - Wolverine, the EF Core outbox, the real
/// endpoints and the start-up migration - against a throwaway PostgreSQL and RabbitMQ container.
/// The mock behavior is the only thing a test changes.
/// </summary>
public sealed class PaymentApiFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _postgres;

    private RabbitMqContainer? _rabbitmq;

    private WebApplication? _app;

    public HttpClient Client { get; private set; } = null!;

    public IMessageBus Bus { get; private set; } = null!;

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

        Uri amqp = new(_rabbitmq.GetConnectionString());
        string[] credentials = amqp.UserInfo.Split(':');

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Environment.EnvironmentName = Environments.Development;
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Payment"] = _postgres.GetConnectionString(),
            ["ConnectionStrings:Messaging"] = _postgres.GetConnectionString(),
            ["Messaging:Schema"] = PaymentService.MessagingSchema,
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

            PaymentService.ConfigureMessaging(options);
        });
        builder.Services.AddPaymentService(builder.Configuration);

        _app = builder.Build();
        _app.UseShopProblemDetails();
        PaymentService.MapEndpoints(_app);

        await _app.StartAsync();

        await PaymentService.MigrateAsync(_app.Services);

        Bus = _app.Services.GetRequiredService<IMessageBus>();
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

/// <summary>One host for every test class that needs the Payment service.</summary>
[CollectionDefinition(Name)]
public sealed class PaymentApiGroup : ICollectionFixture<PaymentApiFixture>
{
    /// <summary>Collection name.</summary>
    public const string Name = "payment-api";
}
