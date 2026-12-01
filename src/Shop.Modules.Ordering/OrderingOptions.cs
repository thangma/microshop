namespace Shop.Modules.Ordering;

/// <summary>
/// The two timeouts of the order saga (docs/ARCHITECTURE.md section 7). Configurable so the tests can
/// work in seconds instead of minutes while production keeps 120 s and 300 s.
/// </summary>
public sealed class OrderingOptions
{
    public const string SectionName = "Ordering";

    /// <summary>How long the saga waits for the payment mock before releasing the stock.</summary>
    public int PaymentTimeoutSeconds { get; set; } = 120;

    /// <summary>How long an order may stay unfinished before it is cancelled with <c>SagaTimeout</c>.</summary>
    public int SagaTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// How long a finished saga stays in the database after the order reached its final status. The row
    /// is what voids a payment that arrives after the order was cancelled, so it outlives the decision
    /// by a grace window and is deleted by the order timer once the window closes (Q14).
    /// </summary>
    public int TombstoneSeconds { get; set; } = 60;

    /// <summary>The tombstone window as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan Tombstone => TimeSpan.FromSeconds(TombstoneSeconds);

    /// <summary>The payment timeout as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan PaymentTimeout => TimeSpan.FromSeconds(PaymentTimeoutSeconds);

    /// <summary>The whole-saga timeout as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan SagaTimeout => TimeSpan.FromSeconds(SagaTimeoutSeconds);

    /// <summary>Rejects settings that would make the saga time out instantly or never.</summary>
    /// <returns>The failures, empty when the options are usable.</returns>
    public IReadOnlyList<string> Validate()
    {
        List<string> failures = [];

        if (PaymentTimeoutSeconds is < 1 or > 3600)
        {
            failures.Add($"{SectionName}:PaymentTimeoutSeconds must be between 1 and 3600, got {PaymentTimeoutSeconds}.");
        }

        if (SagaTimeoutSeconds is < 1 or > 7200)
        {
            failures.Add($"{SectionName}:SagaTimeoutSeconds must be between 1 and 7200, got {SagaTimeoutSeconds}.");
        }

        if (TombstoneSeconds is < 1 or > 3600)
        {
            failures.Add($"{SectionName}:TombstoneSeconds must be between 1 and 3600, got {TombstoneSeconds}.");
        }

        if (SagaTimeoutSeconds <= PaymentTimeoutSeconds)
        {
            failures.Add(
                $"{SectionName}:SagaTimeoutSeconds ({SagaTimeoutSeconds}) must be larger than PaymentTimeoutSeconds ({PaymentTimeoutSeconds}).");
        }

        return failures;
    }
}
