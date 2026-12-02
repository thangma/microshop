using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Shop.BuildingBlocks.Http;

/// <summary>
/// Where the BFFs find the services behind them (docs/ARCHITECTURE.md section 6: HTTP only along
/// client, gateway, BFF, Core/Search/Recommendation). Absolute base addresses, one per downstream.
/// </summary>
public sealed class DownstreamsOptions
{
    public const string SectionName = "Downstreams";

    /// <summary>Base address of Core, for example <c>http://core:8080</c>.</summary>
    public string Core { get; set; } = string.Empty;

    /// <summary>Base address of the Search service.</summary>
    public string Search { get; set; } = string.Empty;

    /// <summary>Base address of the Recommendation service.</summary>
    public string Recommendation { get; set; } = string.Empty;

    /// <summary>Base address of the BFF Web; only the gateway needs it.</summary>
    public string BffWeb { get; set; } = string.Empty;

    /// <summary>Base address of the BFF Mobile; only the gateway needs it.</summary>
    public string BffMobile { get; set; } = string.Empty;

    /// <summary>The three addresses a BFF calls, in the order a failure names them.</summary>
    /// <returns>The settings that must be set for a BFF.</returns>
    public IReadOnlyList<(string Key, string Value)> BffTargets =>
    [
        (nameof(Core), Core),
        (nameof(Search), Search),
        (nameof(Recommendation), Recommendation),
    ];

    /// <summary>The two addresses the gateway routes to.</summary>
    /// <returns>The settings that must be set for the gateway.</returns>
    public IReadOnlyList<(string Key, string Value)> GatewayTargets =>
    [
        (nameof(BffWeb), BffWeb),
        (nameof(BffMobile), BffMobile),
    ];
}

/// <summary>Rejects a downstream address that is not an absolute http(s) URL.</summary>
public sealed class DownstreamsOptionsValidator : IValidateOptions<DownstreamsOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, DownstreamsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<string> failures = [];

        foreach ((string key, string value) in options.BffTargets.Concat(options.GatewayTargets))
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                // Each host requires its own subset (AddShopDownstreams / AddShopGateway), so an
                // address that is absent here is simply not this host's business.
                continue;
            }

            if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                failures.Add($"{DownstreamsOptions.SectionName}:{key} must be an absolute http(s) URL, got '{value}'.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>
/// The three behaviours every downstream call of the BFFs needs (docs/PLAN.md P5.1): a timeout per
/// attempt, a bounded retry for the calls that are safe to repeat, and a circuit breaker that fails
/// fast while a service is down instead of queueing requests on it.
/// </summary>
public sealed class DownstreamResilienceOptions
{
    public const string SectionName = "DownstreamResilience";

    /// <summary>Timeout of one attempt.</summary>
    public int TimeoutSeconds { get; set; } = 5;

    /// <summary>How many times a safe (GET/HEAD) call is attempted before the failure is returned.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>First backoff delay; doubles per attempt.</summary>
    public int BaseDelayMilliseconds { get; set; } = 100;

    /// <summary>Consecutive failures that open the circuit.</summary>
    public int CircuitFailureThreshold { get; set; } = 5;

    /// <summary>How long the circuit stays open before a request is tried again.</summary>
    public int CircuitBreakSeconds { get; set; } = 15;

    /// <summary>The per-attempt timeout.</summary>
    public TimeSpan Timeout => TimeSpan.FromSeconds(TimeoutSeconds);

    /// <summary>The first backoff delay.</summary>
    public TimeSpan BaseDelay => TimeSpan.FromMilliseconds(BaseDelayMilliseconds);

    /// <summary>The cool-down of an open circuit.</summary>
    public TimeSpan CircuitBreak => TimeSpan.FromSeconds(CircuitBreakSeconds);

    /// <summary>Rejects settings that would retry forever, never time out, or trip on the first blip.</summary>
    /// <returns>The failures, empty when the options are usable.</returns>
    public IReadOnlyList<string> Validate()
    {
        List<string> failures = [];

        if (TimeoutSeconds is < 1 or > 120)
        {
            failures.Add($"{SectionName}:TimeoutSeconds must be between 1 and 120, got {TimeoutSeconds}.");
        }

        if (MaxAttempts is < 1 or > 5)
        {
            failures.Add($"{SectionName}:MaxAttempts must be between 1 and 5, got {MaxAttempts}.");
        }

        if (BaseDelayMilliseconds is < 0 or > 5000)
        {
            failures.Add($"{SectionName}:BaseDelayMilliseconds must be between 0 and 5000, got {BaseDelayMilliseconds}.");
        }

        if (CircuitFailureThreshold is < 1 or > 100)
        {
            failures.Add(
                $"{SectionName}:CircuitFailureThreshold must be between 1 and 100, got {CircuitFailureThreshold}.");
        }

        if (CircuitBreakSeconds is < 1 or > 600)
        {
            failures.Add($"{SectionName}:CircuitBreakSeconds must be between 1 and 600, got {CircuitBreakSeconds}.");
        }

        return failures;
    }
}

/// <summary>Registers the downstream clients, the token forwarding and the resilience of the BFFs.</summary>
public static class DownstreamExtensions
{
    /// <summary>The client name of Core.</summary>
    public const string Core = "core";

    /// <summary>The client name of the Search service.</summary>
    public const string Search = "search";

    /// <summary>The client name of the Recommendation service.</summary>
    public const string Recommendation = "recommendation";

    /// <summary>
    /// Registers one named <see cref="HttpClient"/> per downstream with the base address from
    /// <see cref="DownstreamsOptions"/>, the incoming bearer token on every call and the timeout,
    /// retry and circuit breaker of <see cref="DownstreamResilienceOptions"/>.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Configuration holding the two sections.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddShopDownstreams(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<DownstreamsOptions>()
            .Bind(configuration.GetSection(DownstreamsOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DownstreamsOptions>, DownstreamsOptionsValidator>();

        services.AddOptions<DownstreamResilienceOptions>()
            .Bind(configuration.GetSection(DownstreamResilienceOptions.SectionName))
            .Validate(
                options => options.Validate().Count == 0,
                $"{DownstreamResilienceOptions.SectionName} holds settings the BFF cannot use.")
            .ValidateOnStart();

        services.AddHttpContextAccessor();
        services.AddSingleton<DownstreamCircuitBreaker>();
        services.AddTransient<TokenForwardingHandler>();

        DownstreamsOptions downstreams = configuration.GetSection(DownstreamsOptions.SectionName)
            .Get<DownstreamsOptions>() ?? new DownstreamsOptions();

        foreach ((string key, string value) in downstreams.BffTargets)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException(
                    $"Downstreams:{key} is required: a BFF calls Core, Search and Recommendation (docs/INFRA.md section 3).");
            }
        }

        Register(services, Core, downstreams.Core);
        Register(services, Search, downstreams.Search);
        Register(services, Recommendation, downstreams.Recommendation);

        return services;
    }

    private static void Register(IServiceCollection services, string name, string baseAddress)
    {
        services.AddHttpClient(name, client =>
            {
                if (!string.IsNullOrWhiteSpace(baseAddress))
                {
                    client.BaseAddress = new Uri(baseAddress, UriKind.Absolute);
                }
            })
            .AddHttpMessageHandler<TokenForwardingHandler>()
            .AddHttpMessageHandler(provider => new ResilienceHandler(
                name,
                provider.GetRequiredService<DownstreamCircuitBreaker>(),
                provider.GetRequiredService<IOptions<DownstreamResilienceOptions>>(),
                provider.GetRequiredService<ILogger<ResilienceHandler>>()));
    }
}
