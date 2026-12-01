using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shop.Modules.Ordering.Data;
using Shop.Modules.Ordering.Sagas;
using Wolverine;

namespace Shop.Modules.Ordering;

/// <summary>
/// Fires the two deadlines an order is waiting on by publishing the saga's own timer messages. The
/// deadlines live on the order row instead of in the scheduler: a timer scheduled through Wolverine
/// never fired here (docs/QUESTIONS.md Q16), and the row is where the rest of the order's state
/// already lives, so the sweep sees exactly what the saga wrote.
/// </summary>
public sealed class OrderDeadlineSweeper(
    IServiceScopeFactory scopes,
    IMessageBus bus,
    ILogger<OrderDeadlineSweeper> logger) : BackgroundService
{
    /// <summary>How often the deadlines are checked. Well under the shortest configured timeout.</summary>
    private static readonly TimeSpan _interval = TimeSpan.FromMilliseconds(250);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(_interval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await SweepAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A sweep that cannot read the schema yet - the host is still migrating - or cannot
                    // publish must not take the process down with it: the deadlines are on disk and the
                    // next tick is 250 ms away.
                    logger.LogWarning(ex, "The order deadline sweep failed; the next tick tries again");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: the deadlines are on disk and the next host picks them up.
        }
    }

    /// <summary>One pass: publish a timer for every order whose deadline has passed.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    internal async Task SweepAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopes.CreateScope();
        IOrderStore orders = scope.ServiceProvider.GetRequiredService<IOrderStore>();

        IReadOnlyList<DueTimer> due = await orders.DueAsync(DateTimeOffset.UtcNow, cancellationToken)
            .ConfigureAwait(false);

        foreach (DueTimer timer in due)
        {
            // Cleared before publishing: a publish that fails must not put the same order in a loop
            // that fires it again every 250 ms.
            await orders.ClearAsync(timer.OrderId, timer.Timer, cancellationToken).ConfigureAwait(false);

            logger.LogWarning(
                "Order {OrderId}: the {Timer} deadline passed, asking the saga to end it",
                timer.OrderId,
                timer.Timer);

            // Published through the concrete type: the routing rules are per message type, and an
            // object-typed publish would be routed as System.Object.
            if (timer.Timer == OrderTimer.Payment)
            {
                await bus.PublishAsync(new OrderPaymentTimeout(timer.OrderId, TimeSpan.Zero)).ConfigureAwait(false);
            }
            else
            {
                await bus.PublishAsync(new OrderSagaTimeout(timer.OrderId, TimeSpan.Zero)).ConfigureAwait(false);
            }
        }
    }
}
