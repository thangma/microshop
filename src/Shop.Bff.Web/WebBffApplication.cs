using Shop.Bff.Web.Endpoints;
using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Health;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Telemetry;

namespace Shop.Bff.Web;

/// <summary>
/// The composition of the Web BFF, kept out of <c>Program.cs</c> so an integration test builds the same
/// application on a test server instead of a copy that can drift from it.
/// </summary>
public static class WebBffApplication
{
    /// <summary>The service name this host reports to OpenTelemetry (CONVENTIONS section 9).</summary>
    public const string ServiceName = "shop-bff-web";

    /// <summary>Registers authentication, the downstream clients, problem details, telemetry and health.</summary>
    /// <param name="builder">The host builder.</param>
    public static void Configure(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // The BFF validates the token again (defense in depth, docs/ARCHITECTURE.md section 8) and
        // forwards it on every downstream call, so Core still decides who the customer is.
        builder.Services.AddShopAuth(builder.Configuration);
        builder.Services.AddShopDownstreams(builder.Configuration);
        builder.Services.AddShopProblemDetails();
        builder.Services.AddShopTelemetry(builder.Configuration, ServiceName);
        builder.Services.AddShopHealth();
    }

    /// <summary>Maps the BFF Web endpoints of docs/CONTRACTS.md section 2.</summary>
    /// <param name="app">The built application.</param>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseShopProblemDetails();
        app.UseAuthentication();
        app.UseAuthorization();

        WebBffEndpoints.Map(app);

        app.MapShopHealth();
    }
}
