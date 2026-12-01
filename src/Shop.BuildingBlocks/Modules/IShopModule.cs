using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;

namespace Shop.BuildingBlocks.Modules;

/// <summary>
/// One vertical slice the Core host composes (CONVENTIONS section 3): the module registers its
/// own services and maps its own endpoints, and the host only knows this interface.
/// </summary>
public interface IShopModule
{
    /// <summary>Module name, lower case, equal to its database schema name (for example <c>catalog</c>).</summary>
    string Name { get; }

    /// <summary>Registers everything the module owns: its <c>DbContext</c>, handlers, validators.</summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="configuration">The host configuration.</param>
    void AddServices(IServiceCollection services, IConfiguration configuration);

    /// <summary>
    /// Registers what the module publishes and whose assembly holds its handlers. The default does
    /// nothing, so a module without messaging stays a plain module.
    /// </summary>
    /// <param name="options">The Wolverine options being built for this host.</param>
    void ConfigureMessaging(WolverineOptions options)
    {
    }

    /// <summary>Maps the module endpoints under <c>/api/v1/&lt;module&gt;</c> (CONVENTIONS section 7).</summary>
    /// <param name="endpoints">The host endpoint route builder.</param>
    void MapEndpoints(IEndpointRouteBuilder endpoints);
}
