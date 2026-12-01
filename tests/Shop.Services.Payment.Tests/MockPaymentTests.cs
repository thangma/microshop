using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shop.BuildingBlocks.Messaging;
using Shop.Messages.Payment;
using Shouldly;
using Xunit;

namespace Shop.Services.Payment.Tests;

/// <summary>
/// P4.3: each mock mode is a contract with the saga (docs/CONTRACTS.md section 2). Success answers
/// <c>PaymentAuthorized</c>, fail answers <c>PaymentFailed(MockDeclined)</c>, timeout answers nothing
/// at all, random follows its fail rate - and every one of them survives a replay.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PaymentApiGroup.Name)]
public sealed class MockPaymentTests(PaymentApiFixture fixture) : IAsyncLifetime
{
    private const string _behaviorPath = "/api/v1/payment/mock/behavior";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public async Task InitializeAsync() => await SetBehaviorAsync("success", 0, 0);

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task AuthorizePayment_InSuccessMode_PublishesPaymentAuthorized()
    {
        RabbitQueue queue = await OpenQueueAsync();
        var orderId = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new AuthorizePayment(orderId, "alice", 321300m, "VND"));

        PaymentAuthorized? authorized = await NextAsync<PaymentAuthorized>(queue, message => message.OrderId == orderId);

        authorized.ShouldNotBeNull();
        authorized.Amount.ShouldBe(321300m);
        authorized.PaymentId.ShouldNotBe(Guid.Empty);

        JsonElement payment = await PaymentAsync(orderId);

        payment.GetProperty("state").GetString().ShouldBe("Authorized");
        payment.GetProperty("amount").GetDecimal().ShouldBe(321300m);

        // A replay answers with the payment that exists: same id, no second charge.
        await fixture.Bus.InvokeAsync(new AuthorizePayment(orderId, "alice", 321300m, "VND"));

        PaymentAuthorized? replayed = await NextAsync<PaymentAuthorized>(queue, message => message.OrderId == orderId);

        replayed.ShouldNotBeNull();
        replayed.PaymentId.ShouldBe(authorized.PaymentId);
    }

    [Fact]
    public async Task AuthorizePayment_InFailMode_PublishesPaymentFailedWithMockDeclined()
    {
        await SetBehaviorAsync("fail", 0, 0);
        RabbitQueue queue = await OpenQueueAsync();
        var orderId = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new AuthorizePayment(orderId, "alice", 321300m, "VND"));

        PaymentFailed? failed = await NextAsync<PaymentFailed>(queue, message => message.OrderId == orderId);

        failed.ShouldNotBeNull();
        failed.Reason.ShouldBe("MockDeclined");

        JsonElement payment = await PaymentAsync(orderId);

        payment.GetProperty("state").GetString().ShouldBe("Failed");
        payment.GetProperty("reason").GetString().ShouldBe("MockDeclined");

        // The replay answers the same way and writes nothing new.
        await fixture.Bus.InvokeAsync(new AuthorizePayment(orderId, "alice", 321300m, "VND"));

        (await NextAsync<PaymentFailed>(queue, message => message.OrderId == orderId)).ShouldNotBeNull();
    }

    [Fact]
    public async Task AuthorizePayment_InTimeoutMode_AnswersNothing()
    {
        await SetBehaviorAsync("timeout", 0, 0);
        RabbitQueue queue = await OpenQueueAsync();
        var orderId = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new AuthorizePayment(orderId, "alice", 321300m, "VND"));

        // The saga's payment timeout is the only thing that ends the wait, so no message may arrive.
        (await queue.NextAsync(TimeSpan.FromSeconds(4))).ShouldBeNull();

        using HttpResponseMessage payment = await fixture.Client.SendAsync(
            Admin(HttpMethod.Get, $"/api/v1/payment/payments/{orderId}"));

        payment.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AuthorizePayment_InRandomMode_FollowsItsFailRate()
    {
        RabbitQueue queue = await OpenQueueAsync();

        await SetBehaviorAsync("random", 1, 0);

        var alwaysFails = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new AuthorizePayment(alwaysFails, "alice", 1000m, "VND"));

        (await NextAsync<PaymentFailed>(queue, message => message.OrderId == alwaysFails)).ShouldNotBeNull();

        await SetBehaviorAsync("random", 0, 0);

        var alwaysSucceeds = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new AuthorizePayment(alwaysSucceeds, "alice", 1000m, "VND"));

        (await NextAsync<PaymentAuthorized>(queue, message => message.OrderId == alwaysSucceeds)).ShouldNotBeNull();
    }

    [Fact]
    public async Task AuthorizePayment_WithADelay_WaitsBeforeAnswering()
    {
        await SetBehaviorAsync("success", 0, 800);
        RabbitQueue queue = await OpenQueueAsync();
        var orderId = Guid.CreateVersion7();
        var elapsed = Stopwatch.StartNew();

        await fixture.Bus.InvokeAsync(new AuthorizePayment(orderId, "alice", 5000m, "VND"));

        PaymentAuthorized? authorized = await NextAsync<PaymentAuthorized>(queue, message => message.OrderId == orderId);

        elapsed.Stop();
        authorized.ShouldNotBeNull();
        elapsed.Elapsed.ShouldBeGreaterThan(TimeSpan.FromMilliseconds(600));
    }

    [Fact]
    public async Task VoidPayment_VoidsAnAuthorizedPaymentOnce()
    {
        RabbitQueue queue = await OpenQueueAsync();
        var orderId = Guid.CreateVersion7();

        await fixture.Bus.InvokeAsync(new AuthorizePayment(orderId, "alice", 90000m, "VND"));
        (await NextAsync<PaymentAuthorized>(queue, message => message.OrderId == orderId)).ShouldNotBeNull();

        await fixture.Bus.InvokeAsync(new VoidPayment(orderId));

        JsonElement voided = await PaymentAsync(orderId);

        voided.GetProperty("state").GetString().ShouldBe("Voided");

        // A replay changes nothing and publishes nothing: VoidPayment has no answer of its own.
        await fixture.Bus.InvokeAsync(new VoidPayment(orderId));

        (await PaymentAsync(orderId)).GetProperty("state").GetString().ShouldBe("Voided");
        (await queue.NextAsync(TimeSpan.FromSeconds(2))).ShouldBeNull();

        // Voiding an order the mock never saw is not an error either.
        await fixture.Bus.InvokeAsync(new VoidPayment(Guid.CreateVersion7()));

        using HttpResponseMessage unknown = await fixture.Client.SendAsync(
            Admin(HttpMethod.Get, $"/api/v1/payment/payments/{Guid.CreateVersion7()}"));

        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SetBehavior_RejectsAnUnknownModeAndKeepsTheCurrentOne()
    {
        using HttpResponseMessage invalid = await fixture.Client.SendAsync(
            Admin(HttpMethod.Put, _behaviorPath, new { mode = "explode", failRate = 0.5, delayMs = 0 }));

        string body = await invalid.Content.ReadAsStringAsync();

        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);

        JsonElement problem = JsonDocument.Parse(body).RootElement;

        problem.GetProperty("errors").GetProperty("mode")[0].GetString().ShouldNotBeNullOrWhiteSpace();

        using HttpResponseMessage current = await fixture.Client.SendAsync(Admin(HttpMethod.Get, _behaviorPath));

        current.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(current)).GetProperty("mode").GetString().ShouldBe("success");
    }

    private async Task SetBehaviorAsync(string mode, double failRate, int delayMs)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(
            Admin(HttpMethod.Put, _behaviorPath, new { mode, failRate, delayMs }));

        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
    }

    private async Task<JsonElement> PaymentAsync(Guid orderId)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(
            Admin(HttpMethod.Get, $"/api/v1/payment/payments/{orderId}"));

        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);

        return await ReadJsonAsync(response);
    }

    private async Task<RabbitQueue> OpenQueueAsync() =>
        await fixture.Rabbit.BindQueueAsync(
            MessagingOptions.DefaultExchange,
            $"payment-{Guid.CreateVersion7():N}");

    private static async Task<T?> NextAsync<T>(RabbitQueue queue, Func<T, bool> matches)
        where T : class
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);

        while (DateTime.UtcNow < deadline)
        {
            string? payload = await queue.NextAsync(deadline - DateTime.UtcNow);

            if (payload is null)
            {
                return null;
            }

            T? message = JsonSerializer.Deserialize<T>(payload, _json);

            if (message is not null && matches(message))
            {
                return message;
            }
        }

        return null;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        string json = await response.Content.ReadAsStringAsync();

        using var document = JsonDocument.Parse(json);

        return document.RootElement.Clone();
    }

    private static HttpRequestMessage Admin(HttpMethod method, string path, object? body = null)
    {
        HttpRequestMessage request = new(method, path);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-Test-Roles", "admin");

        return request;
    }
}
