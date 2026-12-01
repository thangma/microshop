namespace Shop.Services.Payment.Mock;

/// <summary>How the mock gateway answers the next authorization (docs/CONTRACTS.md section 2).</summary>
public enum MockMode
{
    /// <summary>Authorize after <see cref="MockPaymentBehavior.DelayMs"/>.</summary>
    Success,

    /// <summary>Answer <c>PaymentFailed(MockDeclined)</c>.</summary>
    Fail,

    /// <summary>Never answer, so the saga's payment timeout fires.</summary>
    Timeout,

    /// <summary>Fail with probability <see cref="MockPaymentBehavior.FailRate"/>.</summary>
    Random,
}

/// <summary>The behavior the mock gateway is set to. Changed through <c>PUT /payment/mock/behavior</c>.</summary>
/// <param name="Mode">Which answer to give.</param>
/// <param name="FailRate">Probability of failure in <see cref="MockMode.Random"/>, 0 to 1.</param>
/// <param name="DelayMs">How long to wait before answering; <c>timeout</c> never answers at all.</param>
public sealed record MockPaymentBehavior(MockMode Mode, double FailRate, int DelayMs)
{
    /// <summary>The default: authorize at once.</summary>
    public static MockPaymentBehavior Default { get; } = new(MockMode.Success, 0, 0);
}

/// <summary>
/// The behavior the tests and the demo drive. Held in memory on purpose: it is mock state, not
/// business data, and it must be changeable without a restart (docs/PROGRESS.md, P4.3).
/// </summary>
public sealed class MockPaymentBehaviorStore
{
    private readonly Lock _gate = new();

    private MockPaymentBehavior _behavior = MockPaymentBehavior.Default;

    /// <summary>The behavior to use right now.</summary>
    public MockPaymentBehavior Current
    {
        get
        {
            lock (_gate)
            {
                return _behavior;
            }
        }
    }

    /// <summary>Replaces the behavior.</summary>
    /// <param name="behavior">The new behavior.</param>
    public void Set(MockPaymentBehavior behavior)
    {
        ArgumentNullException.ThrowIfNull(behavior);

        lock (_gate)
        {
            _behavior = behavior;
        }
    }

    /// <summary>Puts the mock back to <see cref="MockPaymentBehavior.Default"/>.</summary>
    public void Reset() => Set(MockPaymentBehavior.Default);
}
