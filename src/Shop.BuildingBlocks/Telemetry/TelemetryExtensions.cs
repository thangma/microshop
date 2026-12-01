using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Shop.BuildingBlocks.Telemetry;

/// <summary>OpenTelemetry wiring shared by every Shop host.</summary>
public static class TelemetryExtensions
{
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
            tracing.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation();

            if (telemetry.Enabled && telemetry.Endpoint is not null)
            {
                tracing.AddOtlpExporter(exporter => exporter.Endpoint = new Uri(telemetry.Endpoint));
            }
        });

        openTelemetry.WithMetrics(metrics =>
        {
            metrics.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeInstrumentation();

            if (telemetry.Enabled && telemetry.Endpoint is not null)
            {
                metrics.AddOtlpExporter(exporter => exporter.Endpoint = new Uri(telemetry.Endpoint));
            }
        });

        return services;
    }
}
