using Wolverine;
using Wolverine.ErrorHandling;

namespace Shop.BuildingBlocks.Messaging;

/// <summary>
/// What happens when a handler throws (docs/CONVENTIONS.md section 5): a bounded number of retries
/// with exponential backoff, then the message goes to Wolverine's dead-letter queue. The bound is
/// configuration (<see cref="MessagingOptions.MaxHandlerAttempts"/>) and it is validated on start, so
/// no environment can be configured into an endless retry loop.
/// </summary>
/// <remarks>
/// This is the global rule; a message or handler can still add its own policy, and Wolverine prefers
/// the more specific one. See docs/RUNBOOK.md for what an operator does with what lands in the queue.
/// </remarks>
public static class FailurePolicies
{
    /// <summary>
    /// The cooldown before each retry: <paramref name="cooldown"/>, then double it, and so on.
    /// </summary>
    /// <param name="maxHandlerAttempts">Total executions allowed, the first one included.</param>
    /// <param name="cooldown">Delay before the first retry.</param>
    /// <returns>One delay per retry; empty when a single attempt is allowed.</returns>
    public static TimeSpan[] RetryDelays(int maxHandlerAttempts, TimeSpan cooldown)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxHandlerAttempts, 1);

        if (cooldown <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cooldown), cooldown, "The cooldown must be positive.");
        }

        int retries = maxHandlerAttempts - 1;
        TimeSpan[] delays = new TimeSpan[retries];

        for (int index = 0; index < retries; index++)
        {
            delays[index] = cooldown * Math.Pow(2, index);
        }

        return delays;
    }

    /// <summary>Applies the bounded policy to every handler of this host.</summary>
    /// <param name="options">Wolverine options, from <c>AddShopMessaging</c>.</param>
    /// <param name="maxHandlerAttempts">Total executions allowed, the first one included.</param>
    /// <param name="cooldown">Delay before the first retry.</param>
    public static void UseBoundedRetries(this WolverineOptions options, int maxHandlerAttempts, TimeSpan cooldown)
    {
        ArgumentNullException.ThrowIfNull(options);

        TimeSpan[] delays = RetryDelays(maxHandlerAttempts, cooldown);

        // One attempt means no retry at all: the message is dead-lettered the first time it fails,
        // because `RetryWithCooldown()` with no delays describes a rule with nothing to do.
        if (delays.Length == 0)
        {
            options.OnAnyException().MoveToErrorQueue();
            return;
        }

        // `OnAnyException` rather than `OnException<Exception>()`: the latter is a type match on
        // exactly that type in some Wolverine versions, and a rule that never fires is worse than none.
        options.OnAnyException().RetryWithCooldown(delays);
    }
}
