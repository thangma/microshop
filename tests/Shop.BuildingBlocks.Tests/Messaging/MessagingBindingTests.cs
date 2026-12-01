using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shop.BuildingBlocks.Messaging;
using Shouldly;
using Xunit;

namespace Shop.BuildingBlocks.Tests.Messaging;

[Trait("Category", "Unit")]
public sealed class MessagingBindingTests
{
    [Fact]
    public void AddShopMessaging_BindsTheConnectionStringAndTheTopLevelRabbitSection()
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Messaging"] = "Host=localhost;Database=shop;Username=core_app;Password=x",
                ["Rabbit:Host"] = "rabbitmq",
                ["Rabbit:Port"] = "5673",
                ["Rabbit:VirtualHost"] = "shop",
                ["Rabbit:User"] = "shop-app",
                ["Rabbit:Password"] = "dev",
            })
            .Build();

        ServiceCollection services = new();
        services.AddShopMessaging(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        MessagingOptions options = provider.GetRequiredService<IOptions<MessagingOptions>>().Value;

        options.ConnectionString.ShouldBe("Host=localhost;Database=shop;Username=core_app;Password=x");
        options.Rabbit.Host.ShouldBe("rabbitmq");
        options.Rabbit.Port.ShouldBe(5673);
        options.Rabbit.VirtualHost.ShouldBe("shop");
        options.Rabbit.User.ShouldBe("shop-app");
        options.Rabbit.Password.ShouldBe("dev");
        options.BuildAmqpUri().ShouldBe("amqp://shop-app:dev@rabbitmq:5673/shop");
    }
}
