using System.Net;
using Shouldly;
using Xunit;

namespace Shop.Gateway.Tests;

/// <summary>
/// P5.2: the entry point of docs/ARCHITECTURE.md section 2 - which route reaches which BFF, who may
/// call the cart and the orders, what the rate limit does, and the correlation id of a request.
/// </summary>
public sealed class GatewayTests(GatewayFixture fixture) : IClassFixture<GatewayFixture>, IAsyncLifetime
{
    public Task InitializeAsync()
    {
        fixture.Forwarded.Clear();

        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Proxy_WhenThePathIsBffWeb_RoutesToTheWebBff()
    {
        using HttpResponseMessage response = await fixture.CreateClient().GetAsync("/bff/web/home");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        ForwardedRequest forwarded = fixture.Forwarded.ShouldHaveSingleItem();

        forwarded.Destination.Host.ShouldBe("bff-web");
        forwarded.Destination.AbsolutePath.ShouldBe("/bff/web/home");
    }

    [Fact]
    public async Task Proxy_WhenThePathIsBffMobile_RoutesToTheMobileBff()
    {
        using HttpResponseMessage response = await fixture.CreateClient().GetAsync("/bff/mobile/products/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e81");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        ForwardedRequest forwarded = fixture.Forwarded.ShouldHaveSingleItem();

        forwarded.Destination.Host.ShouldBe("bff-mobile");
        forwarded.Destination.AbsolutePath.ShouldBe("/bff/mobile/products/0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e81");
    }

    [Fact]
    public async Task Cart_WithoutAToken_Is401AndNeverReachesTheBff()
    {
        using HttpResponseMessage response = await fixture.CreateClient().GetAsync("/bff/web/cart");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        fixture.Forwarded.ShouldBeEmpty();
    }

    [Fact]
    public async Task Cart_WithTheWrongRole_Is403AndNeverReachesTheBff()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/bff/mobile/cart");
        request.Headers.TryAddWithoutValidation("X-Test-Roles", "admin");

        using HttpResponseMessage response = await fixture.CreateClient().SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        fixture.Forwarded.ShouldBeEmpty();
    }

    [Fact]
    public async Task Cart_WithACustomerToken_ReachesTheBff()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/bff/web/orders");
        request.Headers.TryAddWithoutValidation("X-Test-Roles", "customer");
        request.Headers.TryAddWithoutValidation("X-Test-Sub", "alice");

        using HttpResponseMessage response = await fixture.CreateClient().SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        fixture.Forwarded.ShouldHaveSingleItem().Destination.AbsolutePath.ShouldBe("/bff/web/orders");
    }

    [Fact]
    public async Task Requests_AfterThePermitLimit_Are429()
    {
        HttpClient client = fixture.ClientWithPermitLimit(permitLimit: 3);

        for (int request = 0; request < 3; request++)
        {
            using HttpResponseMessage allowed = await client.GetAsync("/bff/web/home");

            allowed.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using HttpResponseMessage rejected = await client.GetAsync("/bff/web/home");

        rejected.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        fixture.Forwarded.Count.ShouldBe(3);
    }

    [Fact]
    public async Task CorrelationId_IsForwardedAndEchoedBack()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/bff/web/home");
        request.Headers.TryAddWithoutValidation("X-Correlation-Id", "correlation-123");

        using HttpResponseMessage response = await fixture.CreateClient().SendAsync(request);

        response.Headers.GetValues("X-Correlation-Id").ShouldHaveSingleItem().ShouldBe("correlation-123");
        fixture.Forwarded.ShouldHaveSingleItem().Headers["X-Correlation-Id"].ShouldBe("correlation-123");
    }

    [Fact]
    public async Task CorrelationId_WhenTheCallerSendsNone_IsGeneratedAndEchoedBack()
    {
        using HttpResponseMessage response = await fixture.CreateClient().GetAsync("/bff/web/home");

        string correlationId = response.Headers.GetValues("X-Correlation-Id").ShouldHaveSingleItem();

        correlationId.ShouldNotBeNullOrWhiteSpace();
        fixture.Forwarded.ShouldHaveSingleItem().Headers["X-Correlation-Id"].ShouldBe(correlationId);
    }
}
