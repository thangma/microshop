using Microsoft.Extensions.Options;
using Shop.BuildingBlocks.Telemetry;
using Shouldly;
using Xunit;

namespace Shop.BuildingBlocks.Tests.Telemetry;

[Trait("Category", "Unit")]
public sealed class TelemetryOptionsValidatorTests
{
    [Fact]
    public void Validate_EnabledWithEndpoint_Succeeds()
    {
        TelemetryOptions options = new() { Enabled = true, Endpoint = "http://otel-collector:4317" };

        ValidateOptionsResult result = new TelemetryOptionsValidator().Validate(null, options);

        result.Succeeded.ShouldBeTrue(result.FailureMessage);
    }

    [Fact]
    public void Validate_EnabledWithoutEndpoint_Fails()
    {
        TelemetryOptions options = new() { Enabled = true, Endpoint = null };

        ValidateOptionsResult result = new TelemetryOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Endpoint");
    }

    [Fact]
    public void Validate_RelativeEndpoint_Fails()
    {
        TelemetryOptions options = new() { Enabled = true, Endpoint = "otel-collector:4317" };

        ValidateOptionsResult result = new TelemetryOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("absolute http(s) URI");
    }

    [Fact]
    public void Validate_DisabledWithoutEndpoint_Succeeds()
    {
        TelemetryOptions options = new() { Enabled = false, Endpoint = null };

        ValidateOptionsResult result = new TelemetryOptionsValidator().Validate(null, options);

        result.Succeeded.ShouldBeTrue(result.FailureMessage);
    }
}
