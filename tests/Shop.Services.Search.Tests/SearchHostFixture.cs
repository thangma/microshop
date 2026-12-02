using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using JasperFx;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Messaging;
using Shop.Messages.Catalog;
using Shop.Services.Search.Contracts;
using Shop.Services.Search.Handlers;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Wolverine;
using Wolverine.Postgresql;
using Wolverine.RabbitMQ;
using Xunit;

// Two fixtures, three containers each: running them side by side starves the other suites of memory.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Shop.Services.Search.Tests;

/// <summary>
/// Hosts the Search service the way the container does - Wolverine, the inbox, the real endpoints and
/// the start-up index creation - against throwaway PostgreSQL, RabbitMQ and (when the backend needs
/// it) OpenSearch containers.
///
/// The events are published by a **second** Wolverine host with no handlers at all, so a product can
/// only reach the index through `shop.events` and the `search` queue. Publishing from the service host
/// itself would prove nothing: it has the handler, and Wolverine would route the message in-process -
/// the illusion that hid the missing route of docs/QUESTIONS.md Q21.
/// </summary>
public abstract class SearchHostFixture : IAsyncLifetime, IDisposable
{
    private const string _openSearchImage = "opensearchproject/opensearch:2.19.0";

    private static readonly string[] _statKeys = ["publish", "deliver_get", "ack"];

    private static readonly string[] _queues = ["search", "wolverine-dead-letter-queue"];

    private PostgreSqlContainer? _postgres;

    private RabbitMqContainer? _rabbitmq;

    private IContainer? _openSearch;

    private WebApplication? _app;

    private IHost? _publisher;

    private string? _managementUrl;

    private string? _postgresConnectionString;

    private readonly TestLogCollector _appLog = new();

    private readonly TestLogCollector _publisherLog = new();

    private string? _handlerReport;

    private string? _managementAuthorization;

    public HttpClient Client { get; private set; } = null!;

    public IMessageBus Bus { get; private set; } = null!;

    /// <summary>The backend under test: <c>opensearch</c> or <c>postgres</c>.</summary>
    protected abstract string Backend { get; }

    private bool UsesOpenSearch =>
        string.Equals(Backend, SearchBackends.OpenSearch, StringComparison.OrdinalIgnoreCase);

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

        string openSearchUrl = "http://localhost:9200";

        if (UsesOpenSearch)
        {
            _openSearch = new ContainerBuilder(_openSearchImage)
                // The security plugin would demand TLS and credentials; the tests talk plain HTTP.
                .WithEnvironment("discovery.type", "single-node")
                .WithEnvironment("DISABLE_SECURITY_PLUGIN", "true")
                .WithEnvironment("OPENSEARCH_JAVA_OPTS", "-Xms512m -Xmx512m")
                .WithPortBinding(9200, true)
                .WithWaitStrategy(Wait.ForUnixContainer()
                    .UntilHttpRequestIsSucceeded(request => request
                        .ForPort(9200)
                        .ForPath("/_cluster/health")))
                .Build();
            await _openSearch.StartAsync();
            openSearchUrl = $"http://{_openSearch.Hostname}:{_openSearch.GetMappedPublicPort(9200)}";
        }

        var amqp = new Uri(_rabbitmq.GetConnectionString());
        string[] credentials = amqp.UserInfo.Split(':');

        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ConnectionStrings:Search"] = _postgres.GetConnectionString(),
            ["ConnectionStrings:Messaging"] = _postgres.GetConnectionString(),
            ["Messaging:Schema"] = SearchService.MessagingSchema,
            ["Messaging:Exchange"] = MessagingOptions.DefaultExchange,
            ["Rabbit:Host"] = amqp.Host,
            ["Rabbit:Port"] = amqp.Port.ToString(CultureInfo.InvariantCulture),
            ["Rabbit:VirtualHost"] = "/",
            ["Rabbit:User"] = credentials[0],
            ["Rabbit:Password"] = credentials[1],
            ["Search:Backend"] = Backend,
            ["Search:IndexName"] = "products",
            ["OpenSearch:Url"] = openSearchUrl,
        };

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Environment.EnvironmentName = Environments.Development;
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_appLog);
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddProblemDetails();
        builder.Services.AddShopMessaging(builder.Configuration, options =>
        {
            // The test host owns a throwaway database, so let Wolverine create its own tables.
            options.AutoBuildMessageStorageOnStartup = AutoCreate.CreateOrUpdate;

            SearchService.ConfigureMessaging(options);

            // Wolverine's own answer to "is this type a handler?", printed when a message is lost.
            _handlerReport = options.DescribeHandlerMatch(typeof(ProductIndexer));
        });
        builder.Services.AddSearchService(builder.Configuration);

        _app = builder.Build();
        _app.UseShopProblemDetails();
        SearchService.MapEndpoints(_app);

        await _app.StartAsync();
        await SearchService.InitializeAsync(_app.Services);

        Client = _app.GetTestClient();

        Bus = await StartPublisherAsync(settings);

        _postgresConnectionString = _postgres.GetConnectionString();
        _managementUrl = FormattableString.Invariant(
            $"http://{_rabbitmq.Hostname}:{_rabbitmq.GetMappedPublicPort(15672)}");
        _managementAuthorization = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{credentials[0]}:{credentials[1]}"));
    }

    /// <summary>Releases the log collectors; xUnit calls this after <see cref="DisposeAsync"/>.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the managed resources this fixture owns.</summary>
    /// <param name="disposing">Whether the call comes from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _appLog.Dispose();
            _publisherLog.Dispose();
        }
    }

    public async Task DisposeAsync()
    {
        if (_publisher is not null)
        {
            await _publisher.StopAsync();
            _publisher.Dispose();
        }

        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        if (_openSearch is not null)
        {
            await _openSearch.DisposeAsync();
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

    /// <summary>Runs one query, the way a client would.</summary>
    /// <param name="text">Free text.</param>
    /// <param name="category">Category filter, empty for all.</param>
    /// <returns>The response body.</returns>
    internal async Task<ProductSearchResponse> QueryAsync(string text, string category = "")
    {
        string url = $"/api/v1/search/products?q={Uri.EscapeDataString(text)}&category={Uri.EscapeDataString(category)}&page=1&pageSize=20";

        return await Client.GetFromJsonAsync<ProductSearchResponse>(url)
            ?? throw new InvalidOperationException("the query endpoint answered nothing");
    }

    /// <summary>
    /// Polls the endpoint until <paramref name="productId"/> is among its hits, or fails at
    /// <paramref name="timeout"/>. The 5 s budget of scenario S8 lives here, not in the transport.
    /// </summary>
    /// <param name="productId">Product the test just published.</param>
    /// <param name="text">Query that should find it.</param>
    /// <param name="timeout">Longest wait.</param>
    /// <returns>The response that contained the product.</returns>
    internal async Task<ProductSearchResponse> WaitForProductAsync(Guid productId, string text, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow.Add(timeout);
        var last = new ProductSearchResponse([], 0);

        while (DateTime.UtcNow < deadline)
        {
            last = await QueryAsync(text);

            if (last.Items.Any(item => item.ProductId == productId))
            {
                return last;
            }

            await Task.Delay(200);
        }

        throw new InvalidOperationException(
            FormattableString.Invariant(
                $"product {productId} did not appear in '{text}' within {timeout.TotalSeconds} s; last: {last.Items.Count} hit(s); {await DiagnoseAsync()}"));
    }

    /// <summary>
    /// What the broker holds when a message did not arrive: whether the queue has a consumer, whether
    /// anything is waiting in it, and what the dead-letter queue collected.
    /// </summary>
    /// <returns>One line for the assertion message.</returns>
    internal async Task<string> DiagnoseAsync()
    {
        if (_managementUrl is null || _managementAuthorization is null)
        {
            return "no broker diagnostics";
        }

        using HttpClient management = new()
        {
            BaseAddress = new Uri(_managementUrl, UriKind.Absolute),
        };
        management.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic",
            _managementAuthorization);

        StringBuilder text = new();

        foreach (string queue in _queues)
        {
            using HttpResponseMessage response = await management.GetAsync($"/api/queues/%2F/{queue}");

            if (!response.IsSuccessStatusCode)
            {
                text.Append(FormattableString.Invariant($"{queue}: HTTP {(int)response.StatusCode}; "));

                continue;
            }

            using var parsed = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            text.Append(FormattableString.Invariant(
                $"{queue}: ready={parsed.RootElement.GetProperty("messages_ready").GetInt32()} unacked={parsed.RootElement.GetProperty("messages_unacknowledged").GetInt32()} consumers={parsed.RootElement.GetProperty("consumers").GetInt32()} stats={Stats(parsed.RootElement)}; "));
        }

        text.Append(FormattableString.Invariant($"handler match: {_handlerReport}; "));
        text.Append(FormattableString.Invariant($"app wolverine: {_appLog.Matching("Wolverine", 6)}; "));
        text.Append(FormattableString.Invariant($"app handler: {_appLog.Matching("handler", 3)}; "));
        text.Append(FormattableString.Invariant($"publisher wolverine: {_publisherLog.Matching("Wolverine", 3)}; "));
        text.Append(await BindingsAsync(management));
        text.Append(await CountAsync(
            "select count(*) from wolverine_search.wolverine_incoming_envelopes",
            "inbox"));
        text.Append(await CountAsync(
            "select count(*) from wolverine_publisher.wolverine_outgoing_envelopes",
            "publisher outbox"));

        return text.ToString();
    }

    /// <summary>Polls the endpoint until the product is gone.</summary>
    /// <param name="productId">Product that was deleted.</param>
    /// <param name="text">Query that used to find it.</param>
    /// <param name="timeout">Longest wait.</param>
    /// <returns>A task that completes when the product is no longer a hit.</returns>
    internal async Task WaitForProductToLeaveAsync(Guid productId, string text, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow.Add(timeout);

        while (DateTime.UtcNow < deadline)
        {
            ProductSearchResponse response = await QueryAsync(text);

            if (!response.Items.Any(item => item.ProductId == productId))
            {
                return;
            }

            await Task.Delay(200);
        }

        throw new InvalidOperationException(
            FormattableString.Invariant($"product {productId} was still in '{text}' after {timeout.TotalSeconds} s"));
    }

    // The counters say whether a message reached the queue at all, which a depth of zero cannot.
    private static string Stats(JsonElement element) =>
        element.TryGetProperty("message_stats", out JsonElement stats)
            ? string.Join(
                "/",
                _statKeys
                    .Select(key => stats.TryGetProperty(key, out JsonElement value)
                        ? FormattableString.Invariant($"{key}={value.GetInt64()}")
                        : FormattableString.Invariant($"{key}=0")))
            : "none";

    private static async Task<string> BindingsAsync(HttpClient management)
    {
        try
        {
            using HttpResponseMessage response = await management.GetAsync("/api/exchanges/%2F/shop.events/bindings");

            if (!response.IsSuccessStatusCode)
            {
                return FormattableString.Invariant($"bindings: HTTP {(int)response.StatusCode}; ");
            }

            using var parsed = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            string keys = string.Join(
                ",",
                parsed.RootElement.EnumerateArray()
                    .Select(binding => binding.TryGetProperty("routing_key", out JsonElement key) ? key.GetString() : null)
                    .Where(key => key is not null));

            return $"bindings: {keys}; ";
        }
        catch (HttpRequestException)
        {
            return "bindings: unreachable; ";
        }
    }

    private async Task<string> CountAsync(string sql, string label)
    {
        if (_postgresConnectionString is null)
        {
            return $"{label}: no database; ";
        }

        try
        {
            await using NpgsqlConnection connection = new(_postgresConnectionString);
            await connection.OpenAsync();

            await using NpgsqlCommand command = new(sql, connection);

            object? scalar = await command.ExecuteScalarAsync();

            return FormattableString.Invariant($"{label}: {scalar}; ");
        }
        catch (NpgsqlException exception)
        {
            return $"{label}: {exception.Message}; ";
        }
    }

    private async Task<IMessageBus> StartPublisherAsync(Dictionary<string, string?> settings)
    {
        var publisherSettings = new Dictionary<string, string?>(settings, StringComparer.Ordinal)
        {
            // Its own schema: the publisher is a different process in production and must not share
            // the service's inbox tables even here.
            [MessagingOptions.SectionName + ":Schema"] = "wolverine_publisher",
        };

        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(publisherSettings);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_publisherLog);

        var messaging = new MessagingOptions();
        builder.Configuration.GetSection(MessagingOptions.SectionName).Bind(messaging);
        messaging.ConnectionString = builder.Configuration.GetConnectionString(MessagingOptions.ConnectionStringName)
            ?? string.Empty;
        builder.Configuration.GetSection(RabbitOptions.SectionName).Bind(messaging.Rabbit);

        builder.Services.AddWolverine(options =>
        {
            options.UseRabbitMq(new Uri(messaging.BuildAmqpUri())).AutoProvision();
            options.PersistMessagesWithPostgresql(messaging.ConnectionString, messaging.Schema);
            options.Durability.Mode = DurabilityMode.Solo;
            options.AutoBuildMessageStorageOnStartup = AutoCreate.CreateOrUpdate;

            // No handlers at all: a message from here can only leave through the broker.
            options.Discovery.DisableConventionalDiscovery();
            options.PublishToShopEvents<ProductUpserted>();
            options.PublishToShopEvents<ProductDeleted>();
        });

        _publisher = builder.Build();
        await _publisher.StartAsync();

        return _publisher.Services.GetRequiredService<IMessageBus>();
    }
}

/// <summary>The OpenSearch-backed service, the default of docs/INFRA.md section 3.</summary>
public sealed class OpenSearchSearchFixture : SearchHostFixture
{
    /// <inheritdoc />
    protected override string Backend => SearchBackends.OpenSearch;
}

/// <summary>The PostgreSQL fallback of docs/INFRA.md section 8.</summary>
public sealed class PostgresSearchFixture : SearchHostFixture
{
    /// <inheritdoc />
    protected override string Backend => SearchBackends.Postgres;
}

/// <summary>One OpenSearch-backed host for every test class that queries it.</summary>
[CollectionDefinition(Name)]
public sealed class OpenSearchSearchGroup : ICollectionFixture<OpenSearchSearchFixture>
{
    /// <summary>Collection name.</summary>
    public const string Name = "search-opensearch";
}

/// <summary>One PostgreSQL-backed host for the fallback tests.</summary>
[CollectionDefinition(Name)]
public sealed class PostgresSearchGroup : ICollectionFixture<PostgresSearchFixture>
{
    /// <summary>Collection name.</summary>
    public const string Name = "search-postgres";
}
