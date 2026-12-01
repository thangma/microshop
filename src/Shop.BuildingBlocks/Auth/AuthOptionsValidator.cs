using Microsoft.Extensions.Options;

namespace Shop.BuildingBlocks.Auth;

/// <summary>Fails startup when authentication settings are missing or unusable.</summary>
public sealed class AuthOptionsValidator : IValidateOptions<AuthOptions>
{
    public ValidateOptionsResult Validate(string? name, AuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<string> failures = [];

        if (!IsAbsoluteHttpUri(options.ValidIssuer))
        {
            failures.Add($"{AuthOptions.SectionName}:ValidIssuer must be an absolute http(s) URI, got '{options.ValidIssuer}'.");
        }

        if (!IsAbsoluteHttpUri(options.MetadataAddress))
        {
            failures.Add($"{AuthOptions.SectionName}:MetadataAddress must be an absolute http(s) URI, got '{options.MetadataAddress}'.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            failures.Add($"{AuthOptions.SectionName}:Audience is required.");
        }

        if (string.IsNullOrWhiteSpace(options.RoleClaimType))
        {
            failures.Add($"{AuthOptions.SectionName}:RoleClaimType is required.");
        }

        if (options.ClockSkewSeconds is < 0 or > 300)
        {
            failures.Add($"{AuthOptions.SectionName}:ClockSkewSeconds must be between 0 and 300, got {options.ClockSkewSeconds}.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    internal static bool IsAbsoluteHttpUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
