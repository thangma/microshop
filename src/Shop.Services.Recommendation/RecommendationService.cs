using Microsoft.Extensions.Options;
using Shop.BuildingBlocks.Messaging;
using Shop.Messages.Catalog;
using Shop.Messages.Ordering;
using Shop.Services.Recommendation.Data;
using Shop.Services.Recommendation.Embeddings;
using Shop.Services.Recommendation.Endpoints;
using Shop.Services.Recommendation.Handlers;
using Wolverine;

namespace Shop.Services.Recommendation;

/// <summary>
/// Composition of the Recommendation service, in one place so the host, the image and the tests build
/// the same process.
/// </summary>
public static class RecommendationService
{
    /// <summary>The Wolverine schema of this service; <c>deploy/postgres/init/01-init.sh</c> creates it.</summary>
    public const string MessagingSchema = "wolverine_reco";

    /// <summary>Name of the <see cref="HttpClient"/> the Ollama provider uses.</summary>
    public const string OllamaClientName = "ollama";

    /// <summary>Registers the options, the provider the configuration asks for, and the store.</summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddRecommendationService(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<EmbeddingsOptions>(configuration.GetSection(EmbeddingsOptions.SectionName));
        services.Configure<OllamaOptions>(configuration.GetSection(OllamaOptions.SectionName));

        EmbeddingsOptions embeddings = configuration.GetSection(EmbeddingsOptions.SectionName).Get<EmbeddingsOptions>()
            ?? new EmbeddingsOptions();

        if (!EmbeddingProviders.IsKnown(embeddings.Provider))
        {
            throw new InvalidOperationException(
                $"Embeddings:Provider must be '{EmbeddingProviders.Ollama}' or '{EmbeddingProviders.Fake}' (docs/INFRA.md section 8).");
        }

        string connectionString = configuration.GetConnectionString("Recommendation") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Recommendation is required: the service owns schema 'reco' (docs/ARCHITECTURE.md section 5).");
        }

        services.AddSingleton(RecommendationStore.CreateDataSource(connectionString));
        services.AddSingleton<RecommendationStore>();

        if (string.Equals(embeddings.Provider, EmbeddingProviders.Ollama, StringComparison.OrdinalIgnoreCase))
        {
            OllamaOptions ollama = configuration.GetSection(OllamaOptions.SectionName).Get<OllamaOptions>()
                ?? new OllamaOptions();

            services.AddHttpClient(OllamaClientName, client =>
            {
                client.BaseAddress = new Uri(ollama.Url, UriKind.Absolute);
                client.Timeout = TimeSpan.FromSeconds(ollama.TimeoutSeconds);
            });

            // Singletons: a handler may only depend on root services (docs/QUESTIONS.md Q24).
            services.AddSingleton<IEmbeddingProvider>(provider => new OllamaEmbeddingProvider(
                provider.GetRequiredService<IHttpClientFactory>().CreateClient(OllamaClientName),
                ollama,
                embeddings.Dimensions));

            return services;
        }

        services.AddSingleton<IEmbeddingProvider>(new FakeEmbeddingProvider(embeddings.Dimensions));

        return services;
    }

    /// <summary>What the service consumes. It publishes nothing: the answer is a synchronous HTTP call.</summary>
    /// <param name="options">Wolverine options.</param>
    public static void ConfigureMessaging(WolverineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.ApplicationAssembly = typeof(ProductVectorHandler).Assembly;
        options.Discovery.IncludeAssembly(typeof(ProductVectorHandler).Assembly);

        // One queue for the three messages: the products to embed, and the orders that say what sold.
        options.ListenToShopEvents(
            "recommendation",
            typeof(ProductUpserted),
            typeof(ProductDeleted),
            typeof(OrderConfirmed));
    }

    /// <summary>Maps the endpoints of <c>docs/CONTRACTS.md</c> section 2.</summary>
    /// <param name="endpoints">The application's endpoint builder.</param>
    public static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RecommendationEndpoints.Map(endpoints);
    }

    /// <summary>Creates the tables, the index and the vector width. Idempotent, run at start-up.</summary>
    /// <param name="services">The built application's service provider.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the schema is ready.</returns>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        RecommendationStore store = services.GetRequiredService<RecommendationStore>();
        IEmbeddingProvider embeddings = services.GetRequiredService<IEmbeddingProvider>();

        await store.InitializeAsync(embeddings.Dimensions, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the provider in use; used by the host's log line and by the tests.</summary>
    /// <param name="services">The built application's service provider.</param>
    /// <returns>The provider name.</returns>
    public static string Provider(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.GetRequiredService<IOptions<EmbeddingsOptions>>().Value.Provider;
    }
}
