namespace Shop.BuildingBlocks.Auth;

/// <summary>Role names and policy names. Defined once so tests and modules cannot drift.</summary>
public static class ShopRoles
{
    public const string Admin = "admin";

    public const string Customer = "customer";

    public const string AdminPolicy = "shop-admin";

    public const string CustomerPolicy = "shop-customer";
}
