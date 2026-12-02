using System.Globalization;
using System.Net;
using System.Net.Http.Json;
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
using Shop.Services.Recommendation.Contracts;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Wolverine;
using Xunit;

namespace Shop.Services.Recommendation.Tests;

/// <summary>
/// Hosts the Recommendation service the way the container does - Wolverine, the inbox, the real
/// endpoints and the start-up schema - against throwaway PostgreSQL and RabbitMQ containers, with the
/// deterministic <c>fake</c> embedding provider (docs/INFRA.md section 8). The real Ollama path needs
/// profile <c>ai</c> and is recorded in PROGRESS instead.
/// </summary>
public sealed class RecommendationApiFixture : IAsyncLifetime, IDisposable
{
    private const int _dimensions = 64;

    private readonly TestLogCollector _log = new();

    private PostgreSqlContainer? _postgres;

    private RabbitMqContainer? _rabbitmq;

    private WebApplication? _app;

    private string? _connectionString;

    public HttpClient Client { get; private set; } = null!;

    public IMessageBus Bus { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _postgres = new PostgreSqlBuilder("pgvector/pgvector:0.8.7-pg17")
            .WithDatabase("shop")
            .Build();
        await _postgres.StartAsync();

        // `deploy/postgres/init/01-init.sh` creates the extension as the superuser on the first boot of
        // the stack; the throwaway database needs the same line before the service creates its tables.
        await using (NpgsqlConnection bootstrap = new(_postgres.GetConnectionString()))
        {
            await bootstrap.OpenAsync();

            await using NpgsqlCommand extension = new("CREATE EXTENSION IF NOT EXISTS vector", bootstrap);
            await extension.ExecuteNonQueryAsync();
        }

        _rabbitmq = new RabbitMqBuilder("rabbitmq:4.4.1-management")
            .WithPortBinding(15672, true)
            .Build();
        await _rabbitmq.StartAsync();

        var amqp = new Uri(_rabbitmq.GetConnectionString());
        string[] credentials = amqp.UserInfo.Split(':');
        _connectionString = _postgres.GetConnectionString();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Environment.EnvironmentName = Environments.Development;
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_log);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ConnectionStrings:Recommendation"] = _connectionString,
            ["ConnectionStrings:Messaging"] = _connectionString,
            ["Messaging:Schema"] = RecommendationService.MessagingSchema,
            ["Messaging:Exchange"] = MessagingOptions.DefaultExchange,
            ["Rabbit:Host"] = amqp.Host,
            ["Rabbit:Port"] = amqp.Port.ToString(CultureInfo.InvariantCulture),
            ["Rabbit:VirtualHost"] = "/",
            ["Rabbit:User"] = credentials[0],
            ["Rabbit:Password"] = credentials[1],
            ["Embeddings:Provider"] = EmbeddingProviders.Fake,
            ["Embeddings:Dimensions"] = _dimensions.ToString(CultureInfo.InvariantCulture),
        });

        builder.Services.AddProblemDetails();
        builder.Services.AddShopMessaging(
            builder.Configuration,
            options =>
            {
                options.AutoBuildMessageStorageOnStartup = AutoCreate.CreateOrUpdate;
                RecommendationService.ConfigureMessaging(options);
            },
            entityFrameworkTransactions: false);
        builder.Services.AddRecommendationService(builder.Configuration);

        _app = builder.Build();
        _app.UseShopProblemDetails();
        RecommendationService.MapEndpoints(_app);

        await _app.StartAsync();
        await RecommendationService.InitializeAsync(_app.Services);

        Client = _app.GetTestClient();
        Bus = _app.Services.GetRequiredService<IMessageBus>();
    }

    /// <summary>Releases the log collector; xUnit calls this after <see cref="DisposeAsync"/>.</summary>
    public void Dispose() => Dispose(true);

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

    /// <summary>
    /// Publishes a message the way another service would: to <c>shop.events</c> under its routing key.
    /// </summary>
    /// <param name="message">The event.</param>
    /// <returns>A task that completes when RabbitMQ has the message.</returns>
    internal async Task PublishAsync(object message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var destination = new Uri(
            FormattableString.Invariant($"rabbitmq://exchange/{MessagingOptions.DefaultExchange}/routing/{MessagingConventions.RoutingKey(message.GetType())}"),
            UriKind.Absolute);

        await Bus.EndpointFor(destination).SendAsync(message);
    }

    /// <summary>Runs one recommendation query.</summary>
    /// <param name="productId">The product to start from.</param>
    /// <param name="limit">How many neighbours to ask for.</param>
    /// <returns>The status code, and the body when there is one.</returns>
    internal async Task<(HttpStatusCode Status, RecommendationResponse? Body)> QueryAsync(Guid productId, int? limit = null)
    {
        string url = limit is null
            ? FormattableString.Invariant($"/api/v1/recommendations/products/{productId}")
            : FormattableString.Invariant($"/api/v1/recommendations/products/{productId}?limit={limit}");

        using HttpResponseMessage response = await Client.GetAsync(url);

        return response.IsSuccessStatusCode
            ? (response.StatusCode, await response.Content.ReadFromJsonAsync<RecommendationResponse>())
            : (response.StatusCode, null);
    }

    /// <summary>Polls until the answer for <paramref name="productId"/> satisfies <paramref name="ready"/>.</summary>
    /// <param name="productId">The product to start from.</param>
    /// <param name="ready">What the answer has to look like.</param>
    /// <param name="expected">Ids the answer must contain, for the failure message.</param>
    /// <param name="timeout">Longest wait.</param>
    /// <returns>The answer that satisfied the predicate.</returns>
    internal async Task<RecommendationResponse> WaitAsync(
        Guid productId,
        Func<RecommendationResponse, bool> ready,
        IReadOnlyCollection<Guid>? expected = null,
        TimeSpan? timeout = null)
    {
        TimeSpan budget = timeout ?? TimeSpan.FromSeconds(5);
        DateTime deadline = DateTime.UtcNow.Add(budget);
        (HttpStatusCode Status, RecommendationResponse? Body) last = (HttpStatusCode.OK, null);

        while (DateTime.UtcNow < deadline)
        {
            last = await QueryAsync(productId);

            if (ready(last.Body ?? new RecommendationResponse([])))
            {
                return last.Body!;
            }

            await Task.Delay(200);
        }

        throw new InvalidOperationException(FormattableString.Invariant(
            $"the neighbours of {productId} were not ready within {budget.TotalSeconds} s; last: {last.Status} with {last.Body?.Items.Count ?? 0} item(s); expected: {string.Join(",", expected ?? [])}; log: {_log.Tail(6)}"));
    }

    /// <summary>Takes the vectors and the counters back to empty, so one fact sees only its own products.</summary>
    /// <returns>A task that completes when the tables are empty.</returns>
    internal async Task ResetAsync()
    {
        await using NpgsqlConnection connection = new(_connectionString);
        await connection.OpenAsync();

        await using NpgsqlCommand truncate = new("TRUNCATE reco.product_vectors, reco.product_purchases", connection);
        await truncate.ExecuteNonQueryAsync();
    }

    /// <summary>Waits until a scalar query returns <paramref name="expected"/>.</summary>
    /// <param name="sql">The query, with an <c>@product_id</c> parameter.</param>
    /// <param name="productId">The product to ask about.</param>
    /// <param name="expected">The value the query must return.</param>
    /// <returns>The value.</returns>
    internal async Task<object?> WaitForScalarAsync(string sql, Guid productId, object expected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);

        DateTime deadline = DateTime.UtcNow.Add(TimeSpan.FromSeconds(5));
        object? value = null;

        while (DateTime.UtcNow < deadline)
        {
            await using NpgsqlConnection connection = new(_connectionString);
            await connection.OpenAsync();

            await using NpgsqlCommand command = new(sql, connection);
            command.Parameters.AddWithValue("product_id", productId);

            value = await command.ExecuteScalarAsync();

            if (Equals(value, expected))
            {
                return value;
            }

            await Task.Delay(200);
        }

        throw new InvalidOperationException(FormattableString.Invariant(
            $"'{sql}' returned {value ?? "null"} instead of {expected}"));
    }

    private void Dispose(bool disposing)
    {
        if (disposing)
        {
            _log.Dispose();
        }
    }
}

/// <summary>One host for every recommendation test.</summary>
[CollectionDefinition(Name)]
public sealed class RecommendationApiGroup : ICollectionFixture<RecommendationApiFixture>
{
    /// <summary>Collection name.</summary>
    public const string Name = "recommendation-api";
}
