using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Shop.BuildingBlocks.Health;

/// <summary>
/// <c>/health/live</c> answers as long as the process is up; <c>/health/ready</c> runs the
/// checks tagged <c>ready</c> (CONVENTIONS section 9).
/// </summary>
public static class HealthExtensions
{
    /// <summary>Registers the health check service. Check registrations are added by each host.</summary>
    public static IServiceCollection AddShopHealth(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddHealthChecks();

        return services;
    }

    /// <summary>Maps the two health endpoints every Shop service exposes.</summary>
    public static IEndpointRouteBuilder MapShopHealth(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready", StringComparer.OrdinalIgnoreCase),
        });

        return endpoints;
    }
}
