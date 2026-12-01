using Wolverine;

namespace Shop.Modules.Ordering.Sagas;

/// <summary>
/// The two timers the saga arms: the payment deadline and the order deadline. They are scheduled
/// through the message context on purpose - a timeout returned from a saga handler is not always
/// scheduled (docs/QUESTIONS.md Q16) - and going through this port keeps the saga unit-testable.
/// </summary>
public interface IOrderTimers
{
    /// <summary>Arms the payment deadline.</summary>
    /// <param name="orderId">Order the timer belongs to; also the saga id.</param>
    /// <param name="delay">How long the payment may take.</param>
    /// <returns>A task.</returns>
    Task ArmPaymentAsync(Guid orderId, TimeSpan delay);

    /// <summary>Arms the deadline of the order as a whole.</summary>
    /// <param name="orderId">Order the timer belongs to; also the saga id.</param>
    /// <param name="delay">How long the order may take.</param>
    /// <returns>A task.</returns>
    Task ArmOrderAsync(Guid orderId, TimeSpan delay);
}

/// <summary><see cref="IOrderTimers"/> over Wolverine's scheduler, so the timer shares the outbox.</summary>
public sealed class OrderTimers(IMessageContext context) : IOrderTimers
{
    /// <inheritdoc />
    public async Task ArmPaymentAsync(Guid orderId, TimeSpan delay) =>
        await context.ScheduleAsync(new OrderPaymentTimeout(orderId, delay), delay).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task ArmOrderAsync(Guid orderId, TimeSpan delay) =>
        await context.ScheduleAsync(new OrderSagaTimeout(orderId, delay), delay).ConfigureAwait(false);
}
