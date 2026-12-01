using Microsoft.Extensions.Configuration;
using Shop.BuildingBlocks.Auth;
using Shouldly;
using Xunit;

namespace Shop.BuildingBlocks.Tests.Auth;

[Trait("Category", "Unit")]
public sealed class AuthOptionsBindingTests
{
    private static IConfiguration BuildConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:ValidIssuer"] = "http://localhost:8180/realms/shop",
                ["Auth:MetadataAddress"] = "http://keycloak:8080/realms/shop/.well-known/openid-configuration",
                ["Auth:Audience"] = "shop-api",
                ["Auth:RoleClaimType"] = "roles",
                ["Auth:RequireHttpsMetadata"] = "false",
                ["Auth:ClockSkewSeconds"] = "45",
            })
            .Build();

    [Fact]
    public void Bind_ReadsEveryProperty()
    {
        AuthOptions options = BuildConfiguration().GetSection(AuthOptions.SectionName).Get<AuthOptions>()
            ?? throw new InvalidOperationException("Auth section did not bind.");

        options.ValidIssuer.ShouldBe("http://localhost:8180/realms/shop");
        options.MetadataAddress.ShouldBe("http://keycloak:8080/realms/shop/.well-known/openid-configuration");
        options.Audience.ShouldBe("shop-api");
        options.RoleClaimType.ShouldBe("roles");
        options.RequireHttpsMetadata.ShouldBeFalse();
        options.ClockSkewSeconds.ShouldBe(45);
    }

    [Fact]
    public void Bind_Defaults_NameClaimIsPreferredUsername()
    {
        AuthOptions options = BuildConfiguration().GetSection(AuthOptions.SectionName).Get<AuthOptions>()
            ?? throw new InvalidOperationException("Auth section did not bind.");

        options.NameClaimType.ShouldBe("preferred_username");
    }

    [Fact]
    public void Bind_ThenValidate_Succeeds()
    {
        AuthOptions options = BuildConfiguration().GetSection(AuthOptions.SectionName).Get<AuthOptions>()
            ?? throw new InvalidOperationException("Auth section did not bind.");

        new AuthOptionsValidator().Validate(null, options).Succeeded.ShouldBeTrue();
    }
}
