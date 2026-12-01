using Microsoft.Extensions.Options;
using Shop.BuildingBlocks.Messaging;
using Shouldly;
using Xunit;

namespace Shop.BuildingBlocks.Tests.Messaging;

[Trait("Category", "Unit")]
public sealed class MessagingOptionsValidatorTests
{
    private static MessagingOptions ValidOptions() => new()
    {
        ConnectionString = "Host=localhost;Database=shop;Username=core_app;Password=dev",
        Schema = "wolverine_core",
        Exchange = "shop.events",
        Rabbit = new RabbitOptions
        {
            Host = "localhost",
            Port = 5672,
            VirtualHost = "shop",
            User = "shop-app",
            Password = "dev",
        },
    };

    [Fact]
    public void Validate_CompleteOptions_Succeeds()
    {
        ValidateOptionsResult result = new MessagingOptionsValidator().Validate(null, ValidOptions());

        result.Succeeded.ShouldBeTrue(result.FailureMessage);
    }

    [Fact]
    public void Validate_MissingConnectionString_FailsWithConnectionStringName()
    {
        MessagingOptions options = ValidOptions();
        options.ConnectionString = string.Empty;

        ValidateOptionsResult result = new MessagingOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("ConnectionStrings:Messaging");
    }

    [Theory]
    [InlineData("Wolverine_Core")]
    [InlineData("wolverine-core")]
    [InlineData("1wolverine")]
    [InlineData("")]
    public void Validate_InvalidSchema_Fails(string schema)
    {
        MessagingOptions options = ValidOptions();
        options.Schema = schema;

        ValidateOptionsResult result = new MessagingOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Schema");
    }

    [Fact]
    public void Validate_MissingRabbitCredentials_FailsWithFieldNames()
    {
        MessagingOptions options = ValidOptions();
        options.Rabbit.User = string.Empty;
        options.Rabbit.Password = string.Empty;

        ValidateOptionsResult result = new MessagingOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Rabbit:User");
        result.FailureMessage.ShouldContain("Rabbit:Password");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70000)]
    public void Validate_PortOutOfRange_Fails(int port)
    {
        MessagingOptions options = ValidOptions();
        options.Rabbit.Port = port;

        ValidateOptionsResult result = new MessagingOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Rabbit:Port");
    }

    [Fact]
    public void Validate_MissingExchange_Fails()
    {
        MessagingOptions options = ValidOptions();
        options.Exchange = string.Empty;

        ValidateOptionsResult result = new MessagingOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Exchange");
    }
}
