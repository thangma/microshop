using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Shop.Modules.Catalog;

/// <summary>
/// The two entry points a module exposes to its host (CONVENTIONS section 3). They delegate to
/// <see cref="CatalogModule"/> so the host and any test compose the module the same way.
/// </summary>
public static class CatalogModuleExtensions
{
    /// <summary>Registers the Catalog module services.</summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="configuration">The host configuration.</param>
    public static IServiceCollection AddCatalogModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        new CatalogModule().AddServices(services, configuration);

        return services;
    }

    /// <summary>Maps the Catalog module endpoints.</summary>
    /// <param name="endpoints">The host endpoint route builder.</param>
    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        new CatalogModule().MapEndpoints(endpoints);

        return endpoints;
    }
}
