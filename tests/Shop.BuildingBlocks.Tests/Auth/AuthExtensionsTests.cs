using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shop.BuildingBlocks.Auth;
using Shouldly;
using Xunit;

namespace Shop.BuildingBlocks.Tests.Auth;

[Trait("Category", "Unit")]
public sealed class AuthExtensionsTests
{
    private static ServiceProvider BuildProvider()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:ValidIssuer"] = "http://localhost:8180/realms/shop",
                ["Auth:MetadataAddress"] = "http://localhost:8180/realms/shop/.well-known/openid-configuration",
                ["Auth:Audience"] = "shop-api",
            })
            .Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddShopAuth(configuration);

        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task AddShopAuth_RegistersAdminAndCustomerPolicies()
    {
        await using ServiceProvider provider = BuildProvider();
        IAuthorizationPolicyProvider policies = provider.GetRequiredService<IAuthorizationPolicyProvider>();

        (await policies.GetPolicyAsync(ShopRoles.AdminPolicy)).ShouldNotBeNull();
        (await policies.GetPolicyAsync(ShopRoles.CustomerPolicy)).ShouldNotBeNull();
    }

    [Fact]
    public async Task AddShopAuth_AdminPolicyRequiresTheAdminRole()
    {
        await using ServiceProvider provider = BuildProvider();
        IAuthorizationPolicyProvider policies = provider.GetRequiredService<IAuthorizationPolicyProvider>();

        AuthorizationPolicy? admin = await policies.GetPolicyAsync(ShopRoles.AdminPolicy);

        admin.ShouldNotBeNull();

        RolesAuthorizationRequirement roles = admin.Requirements.OfType<RolesAuthorizationRequirement>().Single();
        roles.AllowedRoles.ShouldContain(ShopRoles.Admin);
    }
}
