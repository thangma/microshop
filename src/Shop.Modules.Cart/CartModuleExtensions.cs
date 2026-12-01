using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Shop.Modules.Cart;

/// <summary>
/// The two entry points a module exposes to its host (CONVENTIONS section 3). They delegate to
/// <see cref="CartModule"/> so the host and any test compose the module the same way.
/// </summary>
public static class CartModuleExtensions
{
    /// <summary>Registers the Cart module services.</summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="configuration">The host configuration.</param>
    public static IServiceCollection AddCartModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        new CartModule().AddServices(services, configuration);

        return services;
    }

    /// <summary>Maps the Cart module endpoints.</summary>
    /// <param name="endpoints">The host endpoint route builder.</param>
    public static IEndpointRouteBuilder MapCartEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        new CartModule().MapEndpoints(endpoints);

        return endpoints;
    }
}
