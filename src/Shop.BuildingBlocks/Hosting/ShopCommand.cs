namespace Shop.BuildingBlocks.Hosting;

/// <summary>What the host should do with this invocation.</summary>
public enum ShopCommand
{
    /// <summary>Serve HTTP until the host stops.</summary>
    Run,

    /// <summary>Apply module database migrations and exit.</summary>
    Migrate,

    /// <summary>Write development seed data and exit.</summary>
    Seed,
}
