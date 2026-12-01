namespace Shop.BuildingBlocks.Telemetry;

/// <summary>OTLP settings, bound from the <c>Otel</c> section (docs/INFRA.md section 3).</summary>
public sealed class TelemetryOptions
{
    public const string SectionName = "Otel";

    /// <summary>OTLP/gRPC endpoint of the collector, for example <c>http://localhost:4317</c>.</summary>
    public string? Endpoint { get; set; }

    /// <summary>When false, traces and metrics are collected but exported nowhere.</summary>
    public bool Enabled { get; set; } = true;
}
