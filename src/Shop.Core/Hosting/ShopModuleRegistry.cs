using Shop.BuildingBlocks.Modules;
using Shop.Modules.Cart;
using Shop.Modules.Catalog;
using Shop.Modules.Ordering;

namespace Shop.Core.Hosting;

/// <summary>
/// Every module this host composes, in registration order. The list is explicit on purpose: a
/// module is added here when it is finished, not discovered by scanning assemblies, so the
/// composition of the process is one file a reviewer can read.
/// </summary>
internal static class ShopModuleRegistry
{
    /// <summary>Modules the Core host serves.</summary>
    internal static IReadOnlyList<IShopModule> All { get; } =
        [new CatalogModule(), new CartModule(), new OrderingModule()];
}
