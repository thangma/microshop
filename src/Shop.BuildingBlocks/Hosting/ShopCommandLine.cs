namespace Shop.BuildingBlocks.Hosting;

/// <summary>
/// Separates a command word (<c>run</c>, <c>migrate</c>, <c>seed</c>) from the arguments the host
/// itself consumes, so <c>dotnet run --project src/Shop.Core -- migrate</c> never starts a server
/// and <c>--urls</c> keeps working.
/// </summary>
public static class ShopCommandLine
{
    /// <summary>Parses the process arguments.</summary>
    /// <param name="args">Arguments the host was started with.</param>
    /// <returns>The command and the host arguments that remain.</returns>
    /// <exception cref="ArgumentException">The first argument is not a known command word.</exception>
    public static ShopInvocation Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Length == 0 || args[0].StartsWith('-'))
        {
            return new ShopInvocation(ShopCommand.Run, args);
        }

        ShopCommand command = args[0].ToLowerInvariant() switch
        {
            "run" => ShopCommand.Run,
            "migrate" => ShopCommand.Migrate,
            "seed" => ShopCommand.Seed,
            _ => throw new ArgumentException(
                $"Unknown command '{args[0]}'. Expected run, migrate or seed.", nameof(args)),
        };

        return new ShopInvocation(command, args[1..]);
    }
}
