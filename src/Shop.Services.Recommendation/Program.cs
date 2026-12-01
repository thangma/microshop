WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

WebApplication app = builder.Build();

app.MapGet("/health/live", () => Results.Ok(new HealthResponse("live", "Shop.Services.Recommendation")));

app.Run();

internal sealed record HealthResponse(string Status, string Component);

/// <summary>Exposed so integration tests can use <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program { }
