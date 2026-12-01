using Shop.BuildingBlocks.Messaging;
using Shouldly;
using Xunit;

namespace Shop.BuildingBlocks.Tests.Messaging;

[Trait("Category", "Unit")]
public sealed class MessagingOptionsTests
{
    [Fact]
    public void BuildAmqpUri_EscapesCredentialsAndVirtualHost()
    {
        MessagingOptions options = new()
        {
            Rabbit = new RabbitOptions
            {
                Host = "rabbitmq",
                Port = 5672,
                VirtualHost = "shop vhost",
                User = "shop-app",
                Password = "p@ss word",
            },
        };

        options.BuildAmqpUri().ShouldBe("amqp://shop-app:p%40ss%20word@rabbitmq:5672/shop%20vhost");
    }

    [Fact]
    public void BuildAmqpUri_RootVirtualHost_EndsWithSingleSlash()
    {
        MessagingOptions options = new()
        {
            Rabbit = new RabbitOptions { Host = "localhost", VirtualHost = "/", User = "guest", Password = "guest" },
        };

        options.BuildAmqpUri().ShouldBe("amqp://guest:guest@localhost:5672/");
    }

    [Fact]
    public void BuildAmqpUri_BlankHost_FallsBackToLocalhostSoValidationCanReport()
    {
        MessagingOptions options = new()
        {
            Rabbit = new RabbitOptions { Host = "", Port = 0, VirtualHost = "shop", User = "guest", Password = "guest" },
        };

        options.BuildAmqpUri().ShouldBe("amqp://guest:guest@localhost:5672/shop");
    }
}
