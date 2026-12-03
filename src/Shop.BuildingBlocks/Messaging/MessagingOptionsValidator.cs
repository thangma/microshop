using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Shop.BuildingBlocks.Messaging;

/// <summary>Fails startup when the broker or the outbox database cannot be reached as configured.</summary>
public sealed partial class MessagingOptionsValidator : IValidateOptions<MessagingOptions>
{
    public ValidateOptionsResult Validate(string? name, MessagingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<string> failures = [];

        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            failures.Add($"ConnectionStrings:{MessagingOptions.ConnectionStringName} is required (Wolverine outbox and inbox).");
        }

        if (!SchemaPattern().IsMatch(options.Schema))
        {
            failures.Add($"{MessagingOptions.SectionName}:Schema must be a lower-case PostgreSQL identifier, got '{options.Schema}'.");
        }

        if (options.MaxHandlerAttempts is < 1 or > 5)
        {
            failures.Add(
                $"{MessagingOptions.SectionName}:MaxHandlerAttempts must be between 1 and 5, got {options.MaxHandlerAttempts}.");
        }

        if (options.HandlerRetrySeconds is < 1 or > 60)
        {
            failures.Add(
                $"{MessagingOptions.SectionName}:HandlerRetrySeconds must be between 1 and 60, got {options.HandlerRetrySeconds}.");
        }

        if (string.IsNullOrWhiteSpace(options.Exchange))
        {
            failures.Add($"{MessagingOptions.SectionName}:Exchange is required.");
        }

        RabbitOptions rabbit = options.Rabbit ?? new RabbitOptions();

        if (string.IsNullOrWhiteSpace(rabbit.Host))
        {
            failures.Add($"{RabbitOptions.SectionName}:Host is required.");
        }

        if (rabbit.Port is <= 0 or > 65535)
        {
            failures.Add($"{RabbitOptions.SectionName}:Port must be between 1 and 65535, got {rabbit.Port}.");
        }

        if (string.IsNullOrWhiteSpace(rabbit.VirtualHost))
        {
            failures.Add($"{RabbitOptions.SectionName}:VirtualHost is required.");
        }

        if (string.IsNullOrWhiteSpace(rabbit.User))
        {
            failures.Add($"{RabbitOptions.SectionName}:User is required.");
        }

        if (string.IsNullOrWhiteSpace(rabbit.Password))
        {
            failures.Add($"{RabbitOptions.SectionName}:Password is required.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    [GeneratedRegex("^[a-z_][a-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SchemaPattern();
}
