using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Shop.BuildingBlocks.Http;
using Yarp.ReverseProxy.Configuration;

namespace Shop.Gateway;

/// <summary>
/// The two routes and clusters of docs/PLAN.md P5.2, built from the <c>Downstreams</c> section so the
/// addresses come from configuration (<c>Downstreams__BffWeb</c>, <c>Downstreams__BffMobile</c>) instead
/// of from a second, YARP-shaped copy of them in a JSON file.
/// </summary>
public sealed class GatewayProxyConfig(IOptions<DownstreamsOptions> downstreams) : IProxyConfigProvider, IProxyConfig
{
    /// <inheritdoc />
    public IReadOnlyList<RouteConfig> Routes { get; } =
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

    /// <inheritdoc />
    public IReadOnlyList<ClusterConfig> Clusters => Build(downstreams.Value);

    /// <inheritdoc />
    public IChangeToken ChangeToken { get; } = new CancellationChangeToken(CancellationToken.None);

    /// <inheritdoc />
    public IProxyConfig GetConfig() => this;

    private static IReadOnlyList<ClusterConfig> Build(DownstreamsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return
        [
            Cluster("bff-web", options.BffWeb),
            Cluster("bff-mobile", options.BffMobile),
        ];
    }

    private static ClusterConfig Cluster(string id, string address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            throw new InvalidOperationException(
                $"Downstreams:{id.Replace("bff-", "Bff", StringComparison.Ordinal)} is required: the gateway routes to the BFFs (docs/INFRA.md section 3).");
        }

        return new ClusterConfig
        {
            ClusterId = id,
            Destinations = new Dictionary<string, DestinationConfig>(StringComparer.Ordinal)
            {
                [id] = new() { Address = address },
            },
        };
    }
}
