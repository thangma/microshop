using Microsoft.AspNetCore.Authorization;

namespace Shop.BuildingBlocks.Auth;

/// <summary>
/// The two authorization policies every Shop API uses (CONVENTIONS section 7), defined once so a
/// host and a test cannot drift apart.
/// </summary>
public static class ShopPolicies
{
    /// <summary>Adds the <c>shop-admin</c> and <c>shop-customer</c> policies.</summary>
    /// <param name="builder">The authorization builder to extend.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static AuthorizationBuilder AddShopPolicies(this AuthorizationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder
            .AddPolicy(ShopRoles.AdminPolicy, policy => policy.RequireAuthenticatedUser().RequireRole(ShopRoles.Admin))
            .AddPolicy(ShopRoles.CustomerPolicy, policy =>
                policy.RequireAuthenticatedUser().RequireRole(ShopRoles.Customer));
    }
}
