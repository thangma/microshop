namespace Shop.BuildingBlocks.Hosting;

/// <summary>The parsed command line: the command to run and the arguments the host still needs.</summary>
/// <param name="Command">Command word the invocation asked for.</param>
/// <param name="HostArguments">Remaining arguments, unchanged, for the host configuration.</param>
public sealed record ShopInvocation(ShopCommand Command, IReadOnlyList<string> HostArguments);
