using Microsoft.Extensions.Options;
using Shop.BuildingBlocks.Messaging;
using Shouldly;
using Wolverine;
using Xunit;

namespace Shop.BuildingBlocks.Tests.Messaging;

/// <summary>
/// P9.1: the retry budget is bounded and every retry is a cooldown, so a handler that keeps throwing
/// ends in the dead-letter queue instead of spinning (docs/CONVENTIONS.md section 5).
/// </summary>
[Trait("Category", "Unit")]
public sealed class FailurePoliciesTests
{
    [Fact]
    public void RetryDelays_DoublesTheCooldownForEveryRetry()
    {
        TimeSpan[] delays = FailurePolicies.RetryDelays(3, TimeSpan.FromSeconds(2));

        delays.Length.ShouldBe(2);
        delays[0].ShouldBe(TimeSpan.FromSeconds(2));
        delays[1].ShouldBe(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void RetryDelays_OneAttempt_IsNoRetryAtAll()
    {
        FailurePolicies.RetryDelays(1, TimeSpan.FromSeconds(2)).ShouldBeEmpty();
    }

    [Fact]
    public void RetryDelays_IsBoundedByTheAttemptsAskedFor()
    {
        // Every attempt after the first is one delay and nothing else: the length is the budget.
        FailurePolicies.RetryDelays(5, TimeSpan.FromSeconds(1)).Length.ShouldBe(4);
    }

    [Fact]
    public void RetryDelays_RefusesZeroAttempts()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => FailurePolicies.RetryDelays(0, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void RetryDelays_RefusesANonPositiveCooldown()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => FailurePolicies.RetryDelays(3, TimeSpan.Zero));
    }

    [Fact]
    public void UseBoundedRetries_AppliesToEveryHandlerWithoutThrowing()
    {
        // The rule itself lives inside Wolverine's failure chain; what is proved here is that the
        // shape we hand it is accepted, and the arithmetic above bounds it. A wrong shape fails the
        // build or the first host start, which Gate B runs for every app.
        Should.NotThrow(() => new WolverineOptions().UseBoundedRetries(3, TimeSpan.FromSeconds(2)));
        Should.NotThrow(() => new WolverineOptions().UseBoundedRetries(1, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void Validator_RejectsAnAttemptCountOutsideTheBound()
    {
        MessagingOptions options = ValidOptions();
        options.MaxHandlerAttempts = 6;

        ValidateOptionsResult result = new MessagingOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("MaxHandlerAttempts");
    }

    [Fact]
    public void Validator_RejectsACooldownOutsideTheBound()
    {
        MessagingOptions options = ValidOptions();
        options.HandlerRetrySeconds = 0;

        ValidateOptionsResult result = new MessagingOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("HandlerRetrySeconds");
    }

    [Fact]
    public void Validator_AcceptsTheDefaults()
    {
        MessagingOptions options = ValidOptions();

        options.MaxHandlerAttempts.ShouldBe(3);
        options.HandlerRetrySeconds.ShouldBe(2);

        ValidateOptionsResult result = new MessagingOptionsValidator().Validate(null, options);

        result.Succeeded.ShouldBeTrue(result.FailureMessage);
    }

    private static MessagingOptions ValidOptions() => new()
    {
        ConnectionString = "Host=localhost;Database=shop;Username=core_app;Password=dev",
        Schema = "wolverine_core",
        Exchange = "shop.events",
        Rabbit = new RabbitOptions
        {
            Host = "localhost",
            Port = 5672,
            VirtualHost = "shop",
            User = "shop-app",
            Password = "dev",
        },
    };
}
