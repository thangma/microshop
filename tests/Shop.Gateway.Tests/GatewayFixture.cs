using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Yarp.ReverseProxy.Forwarder;

namespace Shop.Gateway.Tests;

/// <summary>
/// Hosts the gateway in-process with the two BFFs replaced by <see cref="StubBffForwarder"/> and the
/// identity provider by <see cref="TestAuthenticationHandler"/> (docs/PLAN.md P5.2).
/// </summary>
public sealed class GatewayFixture : WebApplicationFactory<Program>
{
    /// <summary>Every request YARP forwarded, in order.</summary>
    internal ConcurrentQueue<ForwardedRequest> Forwarded { get; } = new();

    /// <summary>What the BFFs answer; a 200 with a small JSON body by default.</summary>
    internal Func<Uri, HttpResponseMessage> Responder { get; set; } =
        _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"ok\":true}", System.Text.Encoding.UTF8, "application/json"),
        };

    /// <summary>The same gateway with a different permit limit, so the 429 case is its own host.</summary>
    /// <param name="permitLimit">Requests allowed per window.</param>
    /// <returns>A client against a freshly configured host.</returns>
    internal HttpClient ClientWithPermitLimit(int permitLimit) =>
        WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:PermitLimit"] = permitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Gateway:WindowSeconds"] = "60",
            }))).CreateClient();

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.UseEnvironment(Environments.Development);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Otel:Enabled"] = "false",
                ["Auth:ValidIssuer"] = "http://localhost:8180/realms/shop",
                ["Auth:MetadataAddress"] = "http://localhost:8180/realms/shop/.well-known/openid-configuration",
                ["Auth:Audience"] = "shop-api",
                ["Downstreams:BffWeb"] = "http://bff-web",
                ["Downstreams:BffMobile"] = "http://bff-mobile",
                ["Gateway:PermitLimit"] = "1000",
                ["Gateway:WindowSeconds"] = "60",
            }));

        builder.ConfigureTestServices(services =>
        {
            services
                .AddAuthentication(TestAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                    TestAuthenticationHandler.SchemeName,
                    _ => { });

            services.AddSingleton<IForwarderHttpClientFactory>(new StubBffForwarder(this));
        });
    }
}

/// <summary>One request YARP forwarded to a BFF.</summary>
/// <param name="Destination">Absolute destination, for example <c>http://bff-web/bff/web/home</c>.</param>
/// <param name="Headers">Forwarded headers worth asserting on.</param>
internal sealed record ForwardedRequest(Uri Destination, IReadOnlyDictionary<string, string> Headers);

/// <summary>Hands YARP a client whose handler answers from <see cref="GatewayFixture.Responder"/>.</summary>
internal sealed class StubBffForwarder(GatewayFixture fixture) : IForwarderHttpClientFactory
{
    /// <inheritdoc />
    public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return new HttpMessageInvoker(new StubHandler(fixture));
    }

    private sealed class StubHandler(GatewayFixture fixture) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Dictionary<string, string> headers = request.Headers.ToDictionary(
                header => header.Key,
                header => string.Join(',', header.Value),
                StringComparer.OrdinalIgnoreCase);

            fixture.Forwarded.Enqueue(new ForwardedRequest(request.RequestUri!, headers));

            return Task.FromResult(fixture.Responder(request.RequestUri!));
        }
    }
}
