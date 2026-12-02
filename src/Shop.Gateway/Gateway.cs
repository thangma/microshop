using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Http;
using System.Threading.RateLimiting;
using Yarp.ReverseProxy.Configuration;

namespace Shop.Gateway;

/// <summary>
/// The single entry point of docs/ARCHITECTURE.md section 2: two YARP routes, one per BFF, a fixed
/// window rate limit per client, and the correlation id every hop sees.
/// </summary>
public static class Gateway
{
    /// <summary>Name of the rate limiting policy the proxy applies.</summary>
    public const string RateLimitPolicy = "gateway";

    /// <summary>Header carrying the correlation id across the hops of one request.</summary>
    public const string CorrelationHeader = "X-Correlation-Id";

    /// <summary>Registers the reverse proxy, the rate limiter and the gateway's own settings.</summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddShopGateway(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<GatewayOptions>()
            .Bind(configuration.GetSection(GatewayOptions.SectionName))
            .Validate(options => options.Validate().Count == 0, "Gateway settings are not usable.")
            .ValidateOnStart();

        DownstreamsOptions downstreams = configuration.GetSection(DownstreamsOptions.SectionName)
            .Get<DownstreamsOptions>() ?? new DownstreamsOptions();

        services.AddReverseProxy().LoadFromMemory(Routes(), Clusters(downstreams));

        services.AddRateLimiter(options =>
        {
            GatewayOptions gateway = configuration.GetSection(GatewayOptions.SectionName).Get<GatewayOptions>()
                ?? new GatewayOptions();

            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(RateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = gateway.PermitLimit,
                    Window = gateway.Window,
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }));
        });

        return services;
    }

    /// <summary>Maps the proxy and puts the correlation id on every request and response.</summary>
    /// <param name="app">The application.</param>
    /// <returns>The same application.</returns>
    public static WebApplication UseShopGateway(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.Use(async (context, next) =>
        {
            ArgumentNullException.ThrowIfNull(next);

            string correlationId = context.Request.Headers.TryGetValue(CorrelationHeader, out var provided)
                && !string.IsNullOrWhiteSpace(provided.ToString())
                    ? provided.ToString()
                    : Guid.CreateVersion7().ToString();

            // The id goes out again with the request (YARP forwards the incoming headers) and comes back
            // to the caller, so one id names one request in every hop and in its logs.
            context.Request.Headers[CorrelationHeader] = correlationId;
            context.Response.Headers[CorrelationHeader] = correlationId;
            context.TraceIdentifier = correlationId;

            await next(context).ConfigureAwait(false);
        });

        app.UseAuthentication();
        app.UseAuthorization();

        app.Use(async (context, next) =>
        {
            ArgumentNullException.ThrowIfNull(next);

            if (!RequiresCustomer(context.Request.Path))
            {
                await next(context).ConfigureAwait(false);

                return;
            }

            if (context.User.Identity?.IsAuthenticated != true)
            {
                await Results.Unauthorized().ExecuteAsync(context).ConfigureAwait(false);

                return;
            }

            if (!context.User.IsInRole(ShopRoles.Customer))
            {
                await Results.Forbid().ExecuteAsync(context).ConfigureAwait(false);

                return;
            }

            await next(context).ConfigureAwait(false);
        });

        app.UseRateLimiter();

        app.MapReverseProxy().RequireRateLimiting(RateLimitPolicy);

        return app;
    }

    /// <summary>
    /// Whether a path needs a customer token. The catalogue, search, home and product pages are public
    /// (docs/CONTRACTS.md section 2 marks them so); the cart and the orders are not, and the gateway
    /// refuses them here rather than forwarding a request the BFF would refuse anyway.
    /// </summary>
    /// <param name="path">Request path.</param>
    /// <returns><c>true</c> when a customer token is required.</returns>
    public static bool RequiresCustomer(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return path.Contains("/cart", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/orders", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<RouteConfig> Routes() =>
    [
        new()
        {
            RouteId = "bff-web",
            ClusterId = "bff-web",
            Match = new RouteMatch { Path = "/bff/web/{**catch-all}" },
        },
        new()
        {
            RouteId = "bff-mobile",
            ClusterId = "bff-mobile",
            Match = new RouteMatch { Path = "/bff/mobile/{**catch-all}" },
        },
    ];

    private static IReadOnlyList<ClusterConfig> Clusters(DownstreamsOptions downstreams) =>
    [
        new()
        {
            ClusterId = "bff-web",
            Destinations = new Dictionary<string, DestinationConfig>(StringComparer.Ordinal)
            {
                ["bff-web"] = new() { Address = downstreams.BffWeb },
            },
        },
        new()
        {
            ClusterId = "bff-mobile",
            Destinations = new Dictionary<string, DestinationConfig>(StringComparer.Ordinal)
            {
                ["bff-mobile"] = new() { Address = downstreams.BffMobile },
            },
        },
    ];

    /// <summary>One window per client: per authenticated customer when there is one, per address otherwise.</summary>
    private static string PartitionKey(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        string? subject = context.User.FindFirst("sub")?.Value;

        return !string.IsNullOrWhiteSpace(subject)
            ? $"subject:{subject}"
            : $"address:{context.Connection.RemoteIpAddress}";
    }
}
