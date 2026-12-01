using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Health;
using Shop.BuildingBlocks.Http;
using Shop.BuildingBlocks.Messaging;
using Shop.BuildingBlocks.Telemetry;
using Shop.Services.Payment;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddShopTelemetry(builder.Configuration, "payment")
    .AddShopAuth(builder.Configuration)
    .AddShopMessaging(builder.Configuration, PaymentService.ConfigureMessaging)
    .AddShopProblemDetails()
    .AddShopHealth()
    .AddPaymentService(builder.Configuration);

WebApplication app = builder.Build();

app.UseShopProblemDetails();
app.MapShopHealth();
PaymentService.MapEndpoints(app);

// The service owns one schema and one table set; there is no separate `migrate` command here, so
// start-up is what applies the migration (idempotent, docs/QUESTIONS.md Q13).
await PaymentService.MigrateAsync(app.Services);

app.Run();

/// <summary>Exposed so integration tests can use <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program;
