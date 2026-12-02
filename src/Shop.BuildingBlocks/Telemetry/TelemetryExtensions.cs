using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Shop.BuildingBlocks.Telemetry;

/// <summary>OpenTelemetry wiring shared by every Shop host.</summary>
public static class TelemetryExtensions
{
    /// <summary>
    /// The meter Wolverine creates, named <c>Wolverine:{ServiceName}</c>; the wildcard is what the
    /// instrumentation guide asks for, because <c>AddMeter("Wolverine")</c> matches nothing
    /// (docs/QUESTIONS.md Q28).
    /// </summary>
    public const string WolverineMeter = "Wolverine*";

    /// <summary>
    /// The tracing source Wolverine writes its send/handle spans to. Those spans are what makes one
    /// checkout a single trace across the broker (docs/QUESTIONS.md Q28).
    /// </summary>
    public const string WolverineSource = "Wolverine";

    /// <summary>
    /// Adds traces and metrics with the service name <c>shop-&lt;component&gt;</c> (CONVENTIONS section 9).
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Configuration holding the <c>Otel</c> section.</param>
    /// <param name="component">Short component name, for example <c>core</c> or <c>bff-web</c>.</param>
    public static IServiceCollection AddShopTelemetry(
        this IServiceCollection services,
        IConfiguration configuration,
        string component)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(component);

        services.AddOptions<TelemetryOptions>()
            .Bind(configuration.GetSection(TelemetryOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TelemetryOptions>, TelemetryOptionsValidator>();

        TelemetryOptions telemetry = configuration.GetSection(TelemetryOptions.SectionName).Get<TelemetryOptions>()
            ?? new TelemetryOptions();

        string serviceName = component.StartsWith("shop-", StringComparison.Ordinal)
            ? component
            : $"shop-{component}";

        OpenTelemetryBuilder openTelemetry = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName));

        openTelemetry.WithTracing(tracing =>
        {
            tracing
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSource(WolverineSource);

            if (telemetry.Enabled && telemetry.Endpoint is not null)
            {
                tracing.AddOtlpExporter(exporter => exporter.Endpoint = new Uri(telemetry.Endpoint));
            }
        });

        openTelemetry.WithMetrics(metrics =>
        {
            metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter(WolverineMeter);

            if (telemetry.Enabled && telemetry.Endpoint is not null)
            {
                metrics.AddOtlpExporter(exporter => exporter.Endpoint = new Uri(telemetry.Endpoint));
            }
        });

        // Logs go the same way as traces and metrics, so one trace_id ties a request to the log lines
        // of every service that handled it; the collector copies the id into the body for Loki
        // (docs/INFRA.md section 6). `WithLogging` is the supported door in OpenTelemetry 1.21: the
        // `ILoggingBuilder.AddOpenTelemetry` overload this used to call is no longer the public shape
        // (docs/PROGRESS.md P7.2), and it registers the same provider.
        openTelemetry.WithLogging(
            configureBuilder: null,
            configureOptions: options =>
            {
                options.IncludeFormattedMessage = true;
                options.IncludeScopes = true;

                if (telemetry.Enabled && telemetry.Endpoint is not null)
                {
                    options.AddOtlpExporter(exporter => exporter.Endpoint = new Uri(telemetry.Endpoint));
                }
            });

        return services;
    }
}
