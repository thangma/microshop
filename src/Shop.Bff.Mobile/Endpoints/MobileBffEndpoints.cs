using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Http;

namespace Shop.Bff.Mobile.Endpoints;

/// <summary>A product as the mobile app lists it: id, name, price, currency and nothing else.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Name">Display name.</param>
/// <param name="Price">Price in <paramref name="Currency"/>.</param>
/// <param name="Currency">ISO-like currency code.</param>
public sealed record MobileProduct(Guid ProductId, string Name, decimal Price, string Currency);

/// <summary>What the mobile home screen needs.</summary>
/// <param name="Featured">Products to show.</param>
public sealed record MobileHome(IReadOnlyList<MobileProduct> Featured);

/// <summary>A mobile product page: the trimmed product and its trimmed neighbours.</summary>
/// <param name="Product">The product.</param>
/// <param name="Recommendations">Up to five neighbours; empty when Recommendation is down.</param>
public sealed record MobileProductPage(MobileProduct Product, IReadOnlyList<MobileProduct> Recommendations);

/// <summary>
/// The BFF Mobile surface of docs/CONTRACTS.md section 2: the same data as the Web BFF in the trimmed
/// shape a phone wants, plus the cart and order pass-throughs. Less data on the wire is the whole
/// reason this BFF exists.
/// </summary>
public static class MobileBffEndpoints
{
    private const string _prefix = "/bff/mobile";

    /// <summary>Maps every endpoint of the Mobile BFF.</summary>
    /// <param name="endpoints">The application's endpoint builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RouteGroupBuilder mobile = endpoints.MapGroup(_prefix);

        mobile.MapGet("/home", HomeAsync);
        mobile.MapGet("/products/{id:guid}", ProductAsync);

        // Same prefix, second group: the cart and the orders need a customer token, browsing does not.
        // Two parameters, so the lambda is a route handler and not a RequestDelegate.
        RouteGroupBuilder customer = endpoints.MapGroup(_prefix).RequireAuthorization(ShopRoles.CustomerPolicy);

        customer.MapGet("/cart", (HttpContext context, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(context, DownstreamExtensions.Core, "/api/v1/cart", cancellationToken));

        customer.MapPut("/cart/items/{productId:guid}", (HttpContext context, Guid productId, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, $"/api/v1/cart/items/{productId}", cancellationToken));

        customer.MapDelete("/cart/items/{productId:guid}", (HttpContext context, Guid productId, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, $"/api/v1/cart/items/{productId}", cancellationToken));

        customer.MapPost("/cart/checkout", (HttpContext context, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, "/api/v1/cart/checkout", cancellationToken));

        customer.MapGet("/orders/{id:guid}", (HttpContext context, Guid id, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, $"/api/v1/orders/{id}", cancellationToken));

        return endpoints;
    }

    /// <summary>The featured products of the catalogue, trimmed.</summary>
    /// <param name="context">The request in flight.</param>
    /// <param name="factory">Downstream clients.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The home payload, or a <c>503</c> when Core is down.</returns>
    internal static async Task<IResult> HomeAsync(
        HttpContext context,
        IHttpClientFactory factory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(factory);

        try
        {
            (HttpStatusCode status, JsonDocument? body) = await DownstreamJson.GetAsync(
                factory.CreateClient(DownstreamExtensions.Core),
                "/api/v1/catalog/products?page=1&pageSize=8",
                cancellationToken).ConfigureAwait(false);

            if (body is null)
            {
                return DownstreamFailure(status);
            }

            using (body)
            {
                return Results.Ok(new MobileHome([.. body.RootElement.AsArray("items").Select(Trim)]));
            }
        }
        catch (DownstreamUnavailableException exception)
        {
            return DownstreamForwarding.Unavailable(exception);
        }
    }

    /// <summary>One trimmed product and its trimmed neighbours, degrading when Recommendation is down.</summary>
    /// <param name="id">Product id.</param>
    /// <param name="context">The request in flight.</param>
    /// <param name="factory">Downstream clients.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page payload, a <c>404</c> for an unknown product, or a <c>503</c> when Core is down.</returns>
    internal static async Task<IResult> ProductAsync(
        Guid id,
        HttpContext context,
        IHttpClientFactory factory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(factory);

        MobileProduct product;

        try
        {
            (HttpStatusCode status, JsonDocument? body) = await DownstreamJson.GetAsync(
                factory.CreateClient(DownstreamExtensions.Core),
                $"/api/v1/catalog/products/{id}",
                cancellationToken).ConfigureAwait(false);

            if (body is null)
            {
                return DownstreamFailure(status);
            }

            using (body)
            {
                product = Trim(body.RootElement);
            }
        }
        catch (DownstreamUnavailableException exception)
        {
            return DownstreamForwarding.Unavailable(exception);
        }

        List<MobileProduct> recommendations = [];

        try
        {
            (_, JsonDocument? reco) = await DownstreamJson.GetAsync(
                factory.CreateClient(DownstreamExtensions.Recommendation),
                $"/api/v1/recommendations/products/{id}?limit=5",
                cancellationToken).ConfigureAwait(false);

            if (reco is not null)
            {
                using (reco)
                {
                    recommendations = [.. reco.RootElement.AsArray("items").Select(Trim)];
                }
            }
        }
        catch (DownstreamUnavailableException)
        {
            recommendations = [];
        }

        return Results.Ok(new MobileProductPage(product, recommendations));
    }

    private static MobileProduct Trim(JsonElement product) => new(
        product.AsGuid("productId") == Guid.Empty ? product.AsGuid("id") : product.AsGuid("productId"),
        product.AsString("name") ?? string.Empty,
        product.AsDecimal("price"),
        product.AsString("currency") ?? "VND");

    private static IResult DownstreamFailure(HttpStatusCode status) => status == HttpStatusCode.NotFound
        ? Results.Problem(
            title: "Product not found",
            statusCode: (int)HttpStatusCode.NotFound,
            type: "https://shop.local/problems/product-not-found")
        : Results.Problem(
            title: "Downstream failed",
            statusCode: (int)HttpStatusCode.BadGateway,
            type: "https://shop.local/problems/downstream-failed");
}
