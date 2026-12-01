using Microsoft.Extensions.Options;
using Shop.BuildingBlocks.Auth;
using Shouldly;
using Xunit;

namespace Shop.BuildingBlocks.Tests.Auth;

[Trait("Category", "Unit")]
public sealed class AuthOptionsValidatorTests
{
    private static AuthOptions ValidOptions() => new()
    {
        ValidIssuer = "http://localhost:8180/realms/shop",
        MetadataAddress = "http://keycloak:8080/realms/shop/.well-known/openid-configuration",
        Audience = "shop-api",
    };

    [Fact]
    public void Validate_CompleteOptions_Succeeds()
    {
        ValidateOptionsResult result = new AuthOptionsValidator().Validate(null, ValidOptions());

        result.Succeeded.ShouldBeTrue(result.FailureMessage);
    }

    [Fact]
    public void Validate_MissingIssuer_FailsWithFieldName()
    {
        AuthOptions options = ValidOptions();
        options.ValidIssuer = string.Empty;

        ValidateOptionsResult result = new AuthOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("ValidIssuer");
    }

    [Fact]
    public void Validate_IssuerThatIsNotAnAbsoluteUri_Fails()
    {
        AuthOptions options = ValidOptions();
        options.ValidIssuer = "/realms/shop";

        ValidateOptionsResult result = new AuthOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("absolute http(s) URI");
    }

    [Fact]
    public void Validate_MissingMetadataAddress_FailsWithFieldName()
    {
        AuthOptions options = ValidOptions();
        options.MetadataAddress = " ";

        ValidateOptionsResult result = new AuthOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("MetadataAddress");
    }

    [Fact]
    public void Validate_MissingAudience_FailsWithFieldName()
    {
        AuthOptions options = ValidOptions();
        options.Audience = string.Empty;

        ValidateOptionsResult result = new AuthOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Audience");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(301)]
    public void Validate_ClockSkewOutOfRange_Fails(int clockSkewSeconds)
    {
        AuthOptions options = ValidOptions();
        options.ClockSkewSeconds = clockSkewSeconds;

        ValidateOptionsResult result = new AuthOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("ClockSkewSeconds");
    }
}
