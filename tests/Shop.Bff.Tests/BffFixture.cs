using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Shop.Bff.Mobile;
using Shop.Bff.Web;
using Shop.BuildingBlocks.Auth;
using Xunit;

namespace Shop.Bff.Tests;

/// <summary>
/// A BFF on a test server with every downstream replaced. The concrete fixture names the BFF and hands
/// over its two composition methods, so the tests exercise the same pipeline, the same clients and the
/// same handlers the host uses instead of a copy that can drift from them.
/// </summary>
public abstract class BffFixture : IAsyncLifetime
{
    private WebApplication? _app;

    /// <summary>What Core answers.</summary>
    public StubDownstream Core { get; } = new();

    /// <summary>What Search answers.</summary>
    public StubDownstream Search { get; } = new();

    /// <summary>What Recommendation answers.</summary>
    public StubDownstream Recommendation { get; } = new();

    /// <summary>The client of the BFF itself.</summary>
    public HttpClient Client { get; private set; } = null!;

    /// <summary>Registers the BFF's services on the builder.</summary>
    /// <param name="builder">Host builder.</param>
    protected abstract void Configure(WebApplicationBuilder builder);

    /// <summary>Maps the BFF's endpoints on the built application.</summary>
    /// <param name="app">The built application.</param>
    protected abstract void Map(WebApplication app);

    /// <summary>Builds the host with the stubs in place of the real downstreams.</summary>
    /// <returns>A task.</returns>
    public async Task InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Environment.EnvironmentName = Environments.Development;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Downstreams:Core"] = "http://core",
            ["Downstreams:Search"] = "http://search",
            ["Downstreams:Recommendation"] = "http://recommendation",
            ["DownstreamResilience:TimeoutSeconds"] = "2",
            ["DownstreamResilience:MaxAttempts"] = "2",
            ["DownstreamResilience:BaseDelayMilliseconds"] = "0",
            ["DownstreamResilience:CircuitFailureThreshold"] = "3",
            ["DownstreamResilience:CircuitBreakSeconds"] = "30",
            ["Auth:ValidIssuer"] = "http://localhost:8180/realms/shop",
            ["Auth:MetadataAddress"] = "http://localhost:8180/realms/shop/.well-known/openid-configuration",
            ["Auth:Audience"] = "shop-api",
            ["Otel:Enabled"] = "false",
        });

        Configure(builder);

        // The tests have no Keycloak: the same header-driven scheme the module tests use acts as the
        // already-validated token the gateway would hand over.
        builder.Services
            .AddAuthentication(TestAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                TestAuthenticationHandler.SchemeName,
                _ => { });
        builder.Services.AddAuthorizationBuilder().AddShopPolicies();

        ReplaceDownstream(builder, "core", Core);
        ReplaceDownstream(builder, "search", Search);
        ReplaceDownstream(builder, "recommendation", Recommendation);

        _app = builder.Build();

        Map(_app);

        await _app.StartAsync();

        Client = _app.GetTestClient();
    }

    /// <summary>Forgets what the stubs were scripted with, before each test of a class.</summary>
    public void Reset()
    {
        Core.Reset();
        Search.Reset();
        Recommendation.Reset();
    }

    /// <summary>Stops the test server.</summary>
    /// <returns>A task.</returns>
    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
            _app = null;
        }
    }

    /// <summary>Sends a request as a signed-in customer, or anonymously when no role is given.</summary>
    /// <param name="method">HTTP method.</param>
    /// <param name="path">Path below the BFF.</param>
    /// <param name="json">Optional JSON body.</param>
    /// <param name="role">Role to act as, <c>null</c> to send no token at all.</param>
    /// <param name="idempotencyKey">Optional idempotency key, as a checkout sends.</param>
    /// <returns>The response.</returns>
    internal async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? json = null,
        string? role = "customer",
        string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(method, path);

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        if (role is not null)
        {
            request.Headers.Add("X-Test-Roles", role);
            request.Headers.Add("X-Test-Sub", "alice");

            // What the gateway hands over; the BFF must put exactly this on every downstream call.
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer test-token");
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await Client.SendAsync(request);
    }

    /// <summary>Reads a response as JSON.</summary>
    /// <param name="response">The response.</param>
    /// <returns>The parsed body.</returns>
    internal static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);

        using JsonDocument document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

        return document.RootElement.Clone();
    }

    private static void ReplaceDownstream(
        WebApplicationBuilder builder,
        string clientName,
        HttpMessageHandler handler)
    {
        builder.Services.Configure<HttpClientFactoryOptions>(clientName, options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = handler));
    }
}

/// <summary>The Web BFF on a test server.</summary>
public sealed class WebBffFixture : BffFixture
{
    /// <inheritdoc />
    protected override void Configure(WebApplicationBuilder builder) => WebBffApplication.Configure(builder);

    /// <inheritdoc />
    protected override void Map(WebApplication app) => WebBffApplication.Map(app);
}

/// <summary>The Mobile BFF on a test server.</summary>
public sealed class MobileBffFixture : BffFixture
{
    /// <inheritdoc />
    protected override void Configure(WebApplicationBuilder builder) => MobileBffApplication.Configure(builder);

    /// <inheritdoc />
    protected override void Map(WebApplication app) => MobileBffApplication.Map(app);
}

/// <summary>Shares one Web BFF for the whole class.</summary>
[CollectionDefinition(Name)]
public sealed class WebBffGroup : ICollectionFixture<WebBffFixture>
{
    /// <summary>The collection name.</summary>
    public const string Name = "bff-web";
}

/// <summary>Shares one Mobile BFF for the whole class.</summary>
[CollectionDefinition(Name)]
public sealed class MobileBffGroup : ICollectionFixture<MobileBffFixture>
{
    /// <summary>The collection name.</summary>
    public const string Name = "bff-mobile";
}
