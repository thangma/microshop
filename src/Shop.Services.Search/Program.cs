using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Health;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Telemetry;
using Shop.Services.Search;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddShopTelemetry(builder.Configuration, "search")
    .AddShopAuth(builder.Configuration)
    // No DbContext: the index is the only state, so the EF transaction middleware stays off (Q23).
    .AddShopMessaging(builder.Configuration, SearchService.ConfigureMessaging, entityFrameworkTransactions: false)
    .AddShopProblemDetails()
    .AddShopHealth()
    .AddSearchService(builder.Configuration);

WebApplication app = builder.Build();

app.UseShopProblemDetails();
app.MapShopHealth();
SearchService.MapEndpoints(app);

// The index is created before the queue is read, so the first product event never meets a missing
// index; a cluster that is not up yet fails the start, and compose restarts the container.
await SearchService.InitializeAsync(app.Services);

// Guarded so the backend name is only computed when Information is on (CA1873): the argument is a
// service lookup, not a constant.
if (app.Logger.IsEnabled(LogLevel.Information))
{
    app.Logger.LogInformation("Search answers from the {Backend} backend", SearchService.Backend(app.Services));
}

app.Run();

/// <summary>Exposed so integration tests can use <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program;
