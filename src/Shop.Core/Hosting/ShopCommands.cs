using Shop.BuildingBlocks.Hosting;
using Shop.BuildingBlocks.Modules;

namespace Shop.Core.Hosting;

/// <summary>
/// Runs the host long enough to do one job and then stops it. Starting the host (rather than
/// hand-building the services) is what makes <c>migrate</c> meaningful: option validation,
/// Wolverine's outbox schema and every module registration are exercised exactly as at runtime.
/// </summary>
internal static partial class ShopCommands
{
    private const string _loggerCategory = "shop-core";

    /// <summary>Executes <paramref name="command"/> and returns the process exit code.</summary>
    /// <param name="app">The built application.</param>
    /// <param name="command">Command to run.</param>
    /// <returns>0 on success; failures throw, so a partly applied migration is never reported as success.</returns>
    internal static async Task<int> RunAsync(WebApplication app, ShopCommand command)
    {
        ArgumentNullException.ThrowIfNull(app);

        using CancellationTokenSource shutdown = new();
        ILogger logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(_loggerCategory);

        await app.StartAsync(shutdown.Token);

        try
        {
            using IServiceScope scope = app.Services.CreateScope();

            if (command == ShopCommand.Migrate)
            {
                int applied = 0;
                foreach (IModuleMigrations migrations in scope.ServiceProvider.GetServices<IModuleMigrations>())
                {
                    await migrations.ApplyAsync(shutdown.Token);
                    applied++;
                }

                LogMigrateDone(logger, ShopModuleRegistry.All.Count, applied);
            }
            else
            {
                int seeded = 0;
                foreach (IModuleSeeder seeder in scope.ServiceProvider.GetServices<IModuleSeeder>())
                {
                    await seeder.SeedAsync(shutdown.Token);
                    seeded++;
                }

                LogSeedDone(logger, seeded);
            }
        }
        finally
        {
            await app.StopAsync(shutdown.Token);
        }

        return 0;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "migrate: {Modules} module(s) registered, {Applied} migration runner(s) applied")]
    private static partial void LogMigrateDone(ILogger logger, int modules, int applied);

    [LoggerMessage(Level = LogLevel.Information, Message = "seed: {Seeded} seeder(s) done")]
    private static partial void LogSeedDone(ILogger logger, int seeded);
}
