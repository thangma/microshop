using Shop.BuildingBlocks.Hosting;
using Shouldly;
using Xunit;

namespace Shop.BuildingBlocks.Tests.Hosting;

[Trait("Category", "Unit")]
public sealed class ShopCommandLineTests
{
    [Fact]
    public void Parse_NoArguments_RunsTheHostWithNoHostArguments()
    {
        ShopInvocation invocation = ShopCommandLine.Parse([]);

        invocation.Command.ShouldBe(ShopCommand.Run);
        invocation.HostArguments.ShouldBeEmpty();
    }

    [Fact]
    public void Parse_MigrateWord_SelectsMigrateAndDropsTheWord()
    {
        ShopInvocation invocation = ShopCommandLine.Parse(["migrate"]);

        invocation.Command.ShouldBe(ShopCommand.Migrate);
        invocation.HostArguments.ShouldBeEmpty();
    }

    [Fact]
    public void Parse_SeedWord_KeepsTheRemainingHostArguments()
    {
        ShopInvocation invocation = ShopCommandLine.Parse(["seed", "--environment", "Development"]);

        invocation.Command.ShouldBe(ShopCommand.Seed);
        invocation.HostArguments.ShouldBe(["--environment", "Development"]);
    }

    [Fact]
    public void Parse_RunWord_IsAcceptedExplicitly()
    {
        ShopInvocation invocation = ShopCommandLine.Parse(["run"]);

        invocation.Command.ShouldBe(ShopCommand.Run);
        invocation.HostArguments.ShouldBeEmpty();
    }

    [Fact]
    public void Parse_HostFlagFirst_IsPassedThroughToTheHost()
    {
        ShopInvocation invocation = ShopCommandLine.Parse(["--urls", "http://localhost:5100"]);

        invocation.Command.ShouldBe(ShopCommand.Run);
        invocation.HostArguments.ShouldBe(["--urls", "http://localhost:5100"]);
    }

    [Fact]
    public void Parse_CaseInsensitiveCommandWord_IsAccepted()
    {
        ShopCommandLine.Parse(["MIGRATE"]).Command.ShouldBe(ShopCommand.Migrate);
    }

    [Fact]
    public void Parse_UnknownCommandWord_ThrowsInsteadOfSilentlyStartingTheHost()
    {
        ArgumentException exception = Should.Throw<ArgumentException>(() => ShopCommandLine.Parse(["migrat"]));

        exception.Message.ShouldContain("Unknown command 'migrat'");
    }

    [Fact]
    public void Parse_Null_Throws()
    {
        Should.Throw<ArgumentNullException>(() => ShopCommandLine.Parse(null!));
    }
}
