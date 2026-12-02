using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Health;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Telemetry;
using Shop.Gateway;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddShopTelemetry(builder.Configuration, "gateway")
    .AddShopAuth(builder.Configuration)
    .AddShopProblemDetails()
    .AddShopHealth()
    .AddShopGateway(builder.Configuration);

WebApplication app = builder.Build();

app.UseShopProblemDetails();
app.MapShopHealth();
app.UseShopGateway();

app.Run();

/// <summary>Exposed so integration tests can use <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program;
