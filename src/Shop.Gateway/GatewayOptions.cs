namespace Shop.Gateway;

/// <summary>
/// The gateway's own settings, bound from the <c>Gateway</c> section (docs/PLAN.md P5.2): one fixed
/// window per client, and whether the cart and order paths need a customer token.
/// </summary>
public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    /// <summary>Requests a single client may make inside one window.</summary>
    public int PermitLimit { get; set; } = 60;

    /// <summary>Length of the fixed window, in seconds.</summary>
    public int WindowSeconds { get; set; } = 60;

    /// <summary>The window as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan Window => TimeSpan.FromSeconds(WindowSeconds);

    /// <summary>Rejects a limit that would throttle everyone or nobody.</summary>
    /// <returns>The failures, empty when the options are usable.</returns>
    public IReadOnlyList<string> Validate()
    {
        List<string> failures = [];

        if (PermitLimit is < 1 or > 100000)
        {
            failures.Add($"{SectionName}:PermitLimit must be between 1 and 100000, got {PermitLimit}.");
        }

        if (WindowSeconds is < 1 or > 3600)
        {
            failures.Add($"{SectionName}:WindowSeconds must be between 1 and 3600, got {WindowSeconds}.");
        }

        return failures;
    }
}
