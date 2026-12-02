using Microsoft.Extensions.Options;
using Shop.BuildingBlocks.Messaging;
using Shop.Messages.Catalog;
using Shop.Services.Search.Endpoints;
using Shop.Services.Search.Handlers;
using Shop.Services.Search.Indexing;
using Wolverine;

namespace Shop.Services.Search;

/// <summary>
/// Composition of the Search service, in one place so the host, the image and the tests build the
/// same process (the same shape Payment uses).
/// </summary>
public static class SearchService
{
    /// <summary>The Wolverine schema of this service; <c>deploy/postgres/init/01-init.sh</c> creates it.</summary>
    public const string MessagingSchema = "wolverine_search";

    /// <summary>Registers the options and the one index the configured backend needs.</summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddSearchService(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<SearchOptions>(configuration.GetSection(SearchOptions.SectionName));
        services.Configure<OpenSearchOptions>(configuration.GetSection(OpenSearchOptions.SectionName));

        SearchOptions options = configuration.GetSection(SearchOptions.SectionName).Get<SearchOptions>()
            ?? new SearchOptions();

        if (!SearchBackends.IsKnown(options.Backend))
        {
            throw new InvalidOperationException(
                $"Search:Backend must be '{SearchBackends.OpenSearch}' or '{SearchBackends.Postgres}' (docs/INFRA.md section 8).");
        }

        if (string.Equals(options.Backend, SearchBackends.Postgres, StringComparison.OrdinalIgnoreCase))
        {
            string connectionString = configuration.GetConnectionString("Search") ?? string.Empty;

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "ConnectionStrings:Search is required when Search:Backend is 'postgres': the fallback index owns the 'search' schema (docs/ARCHITECTURE.md section 5).");
            }

            services.AddSingleton(PostgresProductIndex.CreateDataSource(connectionString));
            services.AddSingleton<IProductIndex, PostgresProductIndex>();

            return services;
        }

        string url = configuration.GetSection(OpenSearchOptions.SectionName)["Url"] ?? "http://localhost:9200";

        // A singleton, not a typed client: Wolverine refuses to build a handler chain around a
        // service it resolves from the scoped container (the chain cannot be re-arranged around
        // `GetServiceFromScopedContainerFrame`), and the index holds no per-message state anyway.
        services.AddHttpClient(OpenSearchProductIndex.ClientName, client =>
        {
            client.BaseAddress = new Uri(url, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(15);
        });

        services.AddSingleton<IProductIndex>(provider => new OpenSearchProductIndex(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(OpenSearchProductIndex.ClientName),
            provider.GetRequiredService<IOptions<SearchOptions>>(),
            provider.GetRequiredService<ILogger<OpenSearchProductIndex>>()));

        return services;
    }

    /// <summary>What the service consumes. It publishes nothing: the query is a synchronous HTTP call.</summary>
    /// <param name="options">Wolverine options.</param>
    public static void ConfigureMessaging(WolverineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // The service assembles its own handlers, so the assembly is named explicitly - the host may be
        // a test host whose entry assembly knows nothing about Search.
        options.ApplicationAssembly = typeof(ProductIndexerHandler).Assembly;
        options.Discovery.IncludeAssembly(typeof(ProductIndexerHandler).Assembly);

        // One queue for both product events, exactly like every other consumer of the exchange
        // (docs/ARCHITECTURE.md section 6.6).
        options.ListenToShopEvents("search", typeof(ProductUpserted), typeof(ProductDeleted));
    }

    /// <summary>Maps the endpoints of <c>docs/CONTRACTS.md</c> section 2.</summary>
    /// <param name="endpoints">The application's endpoint builder.</param>
    public static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        SearchEndpoints.Map(endpoints);
    }

    /// <summary>Creates the index when it is missing. Idempotent, so start-up can run it.</summary>
    /// <param name="services">The built application's service provider.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the index exists.</returns>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        IProductIndex index = services.GetRequiredService<IProductIndex>();

        await index.EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the resolved options; used by the host's log line and by the tests.</summary>
    /// <param name="services">The built application's service provider.</param>
    /// <returns>The backend name in use.</returns>
    public static string Backend(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.GetRequiredService<IOptions<SearchOptions>>().Value.Backend;
    }
}
