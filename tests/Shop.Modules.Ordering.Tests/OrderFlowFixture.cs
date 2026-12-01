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

    public HttpClient Client { get; private set; } = null!;

    public IMessageBus Bus { get; private set; } = null!;

    /// <summary>What the host logged at warning or worse, for a failing assertion to quote.</summary>
    public string RecentErrors => _hostLog.Tail(6);

    /// <summary>The database this fixture runs on, for a diagnostic that has to look inside it.</summary>
    public string ConnectionString => _postgres!.GetConnectionString();

    /// <summary>Every queue the broker holds, with its consumer and message counts.</summary>
    /// <returns>One line describing the broker, or a note when it is not reachable.</returns>
    public Task<string> QueuesAsync() => _rabbit is null
        ? Task.FromResult("(no management API)")
        : _rabbit.DescribeQueuesAsync();

    internal IServiceProvider Services => _app!.Services;

    /// <summary>
    /// Stops the broker and waits until it really answers nothing, so a checkout that follows is a
    /// checkout with nowhere to deliver to rather than a race against a connection that is still open.
    /// </summary>
    /// <returns>A task.</returns>
    public async Task StopBrokerAsync()
    {
        await _rabbitmq!.StopAsync();

        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (!await _rabbit!.IsReachableAsync())
            {
                return;
            }

            await Task.Delay(500);
        }

        throw new InvalidOperationException("The broker still answered 10 s after it was stopped (S7).");
    }

    /// <summary>
    /// Starts the broker again with the same ports and waits for the management API to answer, so a
    /// test that took the broker away fails at the restart - not thirty seconds later at a wait that
    /// cannot tell "the broker is still down" from "the outbox never drained".
    /// </summary>
    /// <returns>A task.</returns>
    public async Task StartBrokerAsync()
    {
        await _rabbitmq!.StartAsync();

        for (int attempt = 0; attempt < 120; attempt++)
        {
            if (await _rabbit!.IsReachableAsync())
            {
                return;
            }

            await Task.Delay(500);
        }

        throw new InvalidOperationException("The broker did not answer again within 60 s of a restart (S7).");
    }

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
