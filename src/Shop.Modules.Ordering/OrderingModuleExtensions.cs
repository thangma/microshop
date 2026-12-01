using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Shop.Modules.Ordering;

/// <summary>
/// The two entry points a module exposes to its host (CONVENTIONS section 3). They delegate to
/// <see cref="OrderingModule"/> so the host and any test compose the module the same way.
/// </summary>
public static class OrderingModuleExtensions
{
    /// <summary>Registers the Ordering module services.</summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddOrderingModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        new OrderingModule().AddServices(services, configuration);

        return services;
    }

    /// <summary>Maps the Ordering module endpoints.</summary>
    /// <param name="endpoints">The host endpoint route builder.</param>
    /// <returns>The same builder.</returns>
    public static IEndpointRouteBuilder MapOrderingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        new OrderingModule().MapEndpoints(endpoints);

        return endpoints;
    }
}
