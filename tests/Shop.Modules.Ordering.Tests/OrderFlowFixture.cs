using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using JasperFx;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Cart;
using Shop.Modules.Catalog;
using Shop.Services.Payment;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Wolverine;
using Xunit;

namespace Shop.Modules.Ordering.Tests;

/// <summary>
/// The whole flow in one process: Catalog, Cart and Ordering composed the way Shop.Core composes them,
/// plus the Payment service, over a throwaway PostgreSQL and RabbitMQ. Messages really travel through
/// the broker, so S1 to S4 and S6 exercise the outbox, the queues and the saga exactly as the deployed
/// stack does - only the timeouts are seconds instead of minutes.
/// </summary>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The log provider holds a queue and is disposed by the host it is registered on, which DisposeAsync stops.")]
public sealed class OrderFlowFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _postgres;

    private RabbitMqContainer? _rabbitmq;

    private WebApplication? _app;

    private readonly HostLog _hostLog = new();

    private RabbitManagement? _rabbit;

    private string _brokerUser = string.Empty;

    public HttpClient Client { get; private set; } = null!;

    public IMessageBus Bus { get; private set; } = null!;

    /// <summary>What the host logged at warning or worse, for a failing assertion to quote.</summary>
    public string RecentErrors => _hostLog.Tail(6);

    /// <summary>The database this fixture runs on, for a diagnostic that has to look inside it.</summary>
    public string ConnectionString => _postgres!.GetConnectionString();

    /// <summary>
    /// What the durability tables hold: envelopes waiting to be published, and envelopes Wolverine
    /// gave up on. A message that never arrives is in one of those two states, or in neither.
    /// </summary>
    /// <returns>One line, or the reason it could not be read.</returns>
    public async Task<string> OutboxStateAsync()
    {
        try
        {
            await using NpgsqlConnection connection = new(ConnectionString);
            await connection.OpenAsync();
            await using NpgsqlCommand command = new(
                $"""
                 SELECT
                     (SELECT count(*) FROM {MessagingOptions.DefaultSchema}.wolverine_outgoing) AS outgoing,
                     (SELECT count(*) FROM {MessagingOptions.DefaultSchema}.wolverine_dead_letters) AS dead
                 """,
                connection);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();

            if (!await reader.ReadAsync())
            {
                return "the durability tables are empty";
            }

            return $"outbox {reader.GetInt64(0)} waiting, {reader.GetInt64(1)} dead letter(s)";
        }
#pragma warning disable CA1031 // A diagnosis reports what it can see; the assertion is what fails.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return $"the durability tables could not be read: {ex.Message}";
        }
    }

    /// <summary>Every queue the broker holds, with its consumer and message counts.</summary>
    /// <returns>One line describing the broker, or a note when it is not reachable.</returns>
    public Task<string> QueuesAsync() => _rabbit is null
        ? Task.FromResult("(no management API)")
        : _rabbit.DescribeQueuesAsync();

    internal IServiceProvider Services => _app!.Services;

    /// <summary>
    /// Takes the broker away from the application without stopping it: the vhost permissions of the
    /// application's user are emptied, so every publish and every declaration is refused on the channel
    /// (S7). Stopping the container is closer to the sentence in docs/TESTING.md but RabbitMQ did not
    /// come back inside a minute of the restart in CI, and a suite whose broker may or may not return
    /// cannot tell a broken outbox from a broken fixture (docs/QUESTIONS.md Q17).
    /// </summary>
    /// <returns>A task.</returns>
    public Task RevokeBrokerPermissionsAsync() => _rabbit!.SetPermissionsAsync(_brokerUser, "", "", "");

    /// <summary>Gives the application's user its permissions back, so the outbox can drain.</summary>
    /// <returns>A task.</returns>
    public Task RestoreBrokerPermissionsAsync() => _rabbit!.SetPermissionsAsync(_brokerUser, ".*", ".*", ".*");

    /// <summary>
    /// Waits until a queue has a consumer again, and answers how many it saw (S7, after the restore).
    /// </summary>
    /// <param name="queueName">Queue to watch.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <returns>The consumer count.</returns>
    public Task<int> WaitForConsumersAsync(string queueName, TimeSpan timeout) =>
        _rabbit!.WaitForConsumersAsync(queueName, timeout);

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
        builder.Logging.AddProvider(_hostLog);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = _postgres.GetConnectionString(),
            ["ConnectionStrings:Cart"] = _postgres.GetConnectionString(),
            ["ConnectionStrings:Ordering"] = _postgres.GetConnectionString(),
            ["ConnectionStrings:Payment"] = _postgres.GetConnectionString(),
            ["ConnectionStrings:Messaging"] = _postgres.GetConnectionString(),
            ["Messaging:Schema"] = MessagingOptions.DefaultSchema,
            ["Messaging:Exchange"] = MessagingOptions.DefaultExchange,
            ["Rabbit:Host"] = amqp.Host,
            ["Rabbit:Port"] = amqp.Port.ToString(CultureInfo.InvariantCulture),
            ["Rabbit:VirtualHost"] = "/",
            ["Rabbit:User"] = credentials[0],
            ["Rabbit:Password"] = credentials[1],

            // Seconds instead of the production 120 s / 300 s, so S3 does not take five minutes.
            ["Ordering:PaymentTimeoutSeconds"] = "3",
            ["Ordering:SagaTimeoutSeconds"] = "20",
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
            options.AutoBuildMessageStorageOnStartup = AutoCreate.CreateOrUpdate;

            new CatalogModule().ConfigureMessaging(options);
            new CartModule().ConfigureMessaging(options);
            new OrderingModule().ConfigureMessaging(options);
            PaymentService.ConfigureMessaging(options);
        });

        builder.Services.AddCatalogModule(builder.Configuration);
        builder.Services.AddCartModule(builder.Configuration);
        builder.Services.AddOrderingModule(builder.Configuration);
        builder.Services.AddPaymentService(builder.Configuration);

        _app = builder.Build();
        _app.UseShopProblemDetails();

        // Registered inside the problem handler, which turns every exception into a bare 500: this
        // test-only step puts the exception into the body instead, and the assertion prints it, so a
        // failure in CI names its cause instead of the status it produced.
        _app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (Exception ex)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsync(ex.ToString());
            }
        });
        _app.MapCatalogEndpoints();
        _app.MapCartEndpoints();
        _app.MapOrderingEndpoints();
        PaymentService.MapEndpoints(_app);

        await _app.StartAsync();

        using (AsyncServiceScope scope = _app.Services.CreateAsyncScope())
        {
            foreach (IModuleMigrations migrations in scope.ServiceProvider.GetServices<IModuleMigrations>())
            {
                await migrations.ApplyAsync(CancellationToken.None);
            }
        }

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
        _rabbit = new RabbitManagement(management);
        _brokerUser = credentials[0];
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

/// <summary>One host for every flow test.</summary>
[CollectionDefinition(Name)]
public sealed class OrderFlowGroup : ICollectionFixture<OrderFlowFixture>
{
    /// <summary>Collection name.</summary>
    public const string Name = "order-flow";
}
