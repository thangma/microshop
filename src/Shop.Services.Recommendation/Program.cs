using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Health;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Telemetry;
using Shop.Services.Recommendation;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddShopTelemetry(builder.Configuration, "recommendation")
    .AddShopAuth(builder.Configuration)
    // The vectors live in pgvector through plain SQL, so there is no DbContext to enlist (Q23).
    .AddShopMessaging(
        builder.Configuration,
        RecommendationService.ConfigureMessaging,
        entityFrameworkTransactions: false)
    .AddShopProblemDetails()
    .AddShopHealth()
    .AddRecommendationService(builder.Configuration);

WebApplication app = builder.Build();

app.UseShopProblemDetails();
app.MapShopHealth();
RecommendationService.MapEndpoints(app);

// Tables and index first, so the first product event never meets a missing table.
await RecommendationService.InitializeAsync(app.Services);

if (app.Logger.IsEnabled(LogLevel.Information))
{
    app.Logger.LogInformation("Recommendations embed with the {Provider} provider", RecommendationService.Provider(app.Services));
}

app.Run();

/// <summary>Exposed so integration tests can use <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program;
