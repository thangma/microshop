using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shop.BuildingBlocks.Http;
using Shouldly;
using Xunit;

namespace Shop.BuildingBlocks.Tests.Http;

/// <summary>
/// P5.1: the three behaviours the BFFs rely on - a timeout per attempt, a bounded retry of the calls
/// that are safe to repeat, and a circuit breaker that fails fast while a service is down.
/// </summary>
[Trait("Category", "Unit")]
public sealed class DownstreamResilienceTests
{
    private static readonly DownstreamResilienceOptions _options = new()
    {
        TimeoutSeconds = 5,
        MaxAttempts = 3,
        BaseDelayMilliseconds = 0,
        CircuitFailureThreshold = 3,
        CircuitBreakSeconds = 30,
    };

    [Fact]
    public async Task SendAsync_RetriesAGetAndReturnsTheSuccessfulAnswer()
    {
        var inner = new ScriptedHandler(
            () => throw new HttpRequestException("boom"),
            () => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(Handler(inner, new DownstreamCircuitBreaker())) { BaseAddress = new Uri("http://core") };

        using HttpResponseMessage response = await client.GetAsync("/api/v1/cart", CancellationToken.None);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        inner.Calls.ShouldBe(2);
    }

    [Fact]
    public async Task SendAsync_DoesNotRepeatAPost()
    {
        var inner = new ScriptedHandler(() => throw new HttpRequestException("boom"));
        using var client = new HttpClient(Handler(inner, new DownstreamCircuitBreaker())) { BaseAddress = new Uri("http://core") };

        await Should.ThrowAsync<DownstreamUnavailableException>(() => client.PostAsync(
            "/api/v1/cart/checkout",
            new StringContent("{}"),
            CancellationToken.None));

        inner.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task SendAsync_GivesUpAfterTheConfiguredAttempts()
    {
        var inner = new ScriptedHandler(() => throw new HttpRequestException("boom"));
        using var client = new HttpClient(Handler(inner, new DownstreamCircuitBreaker())) { BaseAddress = new Uri("http://core") };

        DownstreamUnavailableException exception = await Should.ThrowAsync<DownstreamUnavailableException>(
            () => client.GetAsync("/api/v1/catalog/products", CancellationToken.None));

        exception.Downstream.ShouldBe("core");
        inner.Calls.ShouldBe(3);
    }

    [Fact]
    public async Task SendAsync_OpensTheCircuitAfterTheThresholdAndThenFailsWithoutCallingTheService()
    {
        var breaker = new DownstreamCircuitBreaker();
        var inner = new ScriptedHandler(() => throw new HttpRequestException("boom"));
        using var client = new HttpClient(Handler(inner, breaker)) { BaseAddress = new Uri("http://core") };

        for (int attempt = 0; attempt < 3; attempt++)
        {
            await Should.ThrowAsync<DownstreamUnavailableException>(
                () => client.GetAsync("/api/v1/catalog/products", CancellationToken.None));
        }

        int callsBeforeTheCircuitOpened = inner.Calls;

        await Should.ThrowAsync<DownstreamUnavailableException>(
            () => client.GetAsync("/api/v1/catalog/products", CancellationToken.None));

        // The open circuit answered without spending an attempt on the service.
        inner.Calls.ShouldBe(callsBeforeTheCircuitOpened);
    }

    [Fact]
    public void RecordSuccess_ClosesACircuitThatWasOpen()
    {
        var breaker = new DownstreamCircuitBreaker();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            breaker.RecordFailure("core", now, _options);
        }

        breaker.IsOpen("core", now, out _).ShouldBeTrue();

        breaker.RecordSuccess("core");

        breaker.IsOpen("core", now, out _).ShouldBeFalse();
    }

    [Fact]
    public void IsOpen_ClosesByItselfOnceTheCoolDownPassed()
    {
        var breaker = new DownstreamCircuitBreaker();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            breaker.RecordFailure("core", now, _options);
        }

        breaker.IsOpen("core", now, out DateTimeOffset openUntil).ShouldBeTrue();
        openUntil.ShouldBe(now + _options.CircuitBreak);

        breaker.IsOpen("core", now.Add(_options.CircuitBreak).AddSeconds(1), out _).ShouldBeFalse();
    }

    [Fact]
    public void Validate_RejectsSettingsThatWouldRetryForever()
    {
        new DownstreamResilienceOptions { MaxAttempts = 99 }.Validate().ShouldNotBeEmpty();
        new DownstreamResilienceOptions { TimeoutSeconds = 0 }.Validate().ShouldNotBeEmpty();
        new DownstreamResilienceOptions().Validate().ShouldBeEmpty();
    }

    private static ResilienceHandler Handler(HttpMessageHandler inner, DownstreamCircuitBreaker breaker) =>
        new("core", breaker, Options.Create(_options), NullLogger<ResilienceHandler>.Instance)
        {
            InnerHandler = inner,
        };

    /// <summary>The downstream, answering from a script and counting what it was asked.</summary>
    private sealed class ScriptedHandler(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;

            Func<HttpResponseMessage> answer = answers[Math.Min(Calls - 1, answers.Length - 1)];

            return Task.FromResult(answer());
        }
    }
}
