using Shop.BuildingBlocks.Hosting;
using Shop.Core.Hosting;

ShopInvocation invocation = ShopCommandLine.Parse(args);

await using WebApplication app = ShopHost.Build(invocation);

if (invocation.Command != ShopCommand.Run)
{
    return await ShopCommands.RunAsync(app, invocation.Command);
}

app.Run();

return 0;

/// <summary>Exposed so integration tests can use <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program { }
