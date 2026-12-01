using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Health;
using Shop.BuildingBlocks.Hosting;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Modules;
using Shop.BuildingBlocks.Telemetry;

namespace Shop.Core.Hosting;

/// <summary>
/// Builds the Core host: BuildingBlocks, then every module in <see cref="ShopModuleRegistry"/>.
/// Both the web server and the <c>migrate</c>/<c>seed</c> commands use this, so a command always
/// sees exactly the services the running host sees.
/// </summary>
internal static class ShopHost
{
    private const string _ephemeralUrl = "http://127.0.0.1:0";

    /// <summary>Builds the application without starting it.</summary>
    /// <param name="invocation">Parsed command line.</param>
    /// <returns>The configured application.</returns>
    internal static WebApplication Build(ShopInvocation invocation)
    {
        ArgumentNullException.ThrowIfNull(invocation);

        WebApplicationBuilder builder = WebApplication.CreateBuilder([.. invocation.HostArguments]);

        if (invocation.Command != ShopCommand.Run)
        {
            // A command must not fail because the development server already holds port 5100.
            builder.WebHost.UseUrls(_ephemeralUrl);
        }

        builder.Services
            .AddShopTelemetry(builder.Configuration, "core")
            .AddShopAuth(builder.Configuration)
            .AddShopMessaging(builder.Configuration, options =>
            {
                foreach (IShopModule module in ShopModuleRegistry.All)
                {
                    module.ConfigureMessaging(options);
                }
            })
            .AddShopProblemDetails()
            .AddShopHealth();

        foreach (IShopModule module in ShopModuleRegistry.All)
        {
            module.AddServices(builder.Services, builder.Configuration);
        }

        WebApplication app = builder.Build();

        app.UseShopProblemDetails();
        app.MapShopHealth();

        foreach (IShopModule module in ShopModuleRegistry.All)
        {
            module.MapEndpoints(app);
        }

        return app;
    }
}
