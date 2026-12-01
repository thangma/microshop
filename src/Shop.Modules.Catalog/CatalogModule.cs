using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shop.BuildingBlocks.Modules;

namespace Shop.Modules.Catalog;

/// <summary>
/// The Catalog module. P2.1 only puts it in the host: persistence, endpoints and the seeder arrive
/// with the tasks that own them, and each of those fills in one of these methods.
/// </summary>
public sealed class CatalogModule : IShopModule
{
    /// <inheritdoc />
    public string Name => "catalog";

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => ArgumentNullException.ThrowIfNull(endpoints);
}
