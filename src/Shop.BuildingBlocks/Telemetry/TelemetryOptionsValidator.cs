using Microsoft.Extensions.Options;

namespace Shop.BuildingBlocks.Telemetry;

/// <summary>An enabled exporter without a usable endpoint is a configuration error, not a silent no-op.</summary>
public sealed class TelemetryOptionsValidator : IValidateOptions<TelemetryOptions>
{
    public ValidateOptionsResult Validate(string? name, TelemetryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        List<string> failures = [];

        if (string.IsNullOrWhiteSpace(options.Endpoint))
        {
            failures.Add($"{TelemetryOptions.SectionName}:Endpoint is required when telemetry is enabled (set {TelemetryOptions.SectionName}:Enabled=false to opt out).");
        }
        else if (!Uri.TryCreate(options.Endpoint, UriKind.Absolute, out Uri? endpoint)
                 || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            failures.Add($"{TelemetryOptions.SectionName}:Endpoint must be an absolute http(s) URI, got '{options.Endpoint}'.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
