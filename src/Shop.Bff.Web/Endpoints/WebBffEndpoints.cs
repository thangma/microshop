using System.Net;
using System.Text.Json;
using Shop.BuildingBlocks.Auth;
using Shop.BuildingBlocks.Http;

namespace Shop.Bff.Web.Endpoints;

/// <summary>One product as the storefront lists it.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Sku">Stock keeping unit.</param>
/// <param name="Name">Display name.</param>
/// <param name="Category">Category.</param>
/// <param name="Price">Price in <paramref name="Currency"/>.</param>
/// <param name="Currency">ISO-like currency code.</param>
public sealed record WebProductSummary(
    Guid ProductId,
    string Sku,
    string Name,
    string Category,
    decimal Price,
    string Currency);

/// <summary>What the storefront home page needs, in one call.</summary>
/// <param name="Featured">Products to show.</param>
/// <param name="Categories">Categories the catalogue has, alphabetical.</param>
public sealed record WebHome(IReadOnlyList<WebProductSummary> Featured, IReadOnlyList<string> Categories);

/// <summary>A product page: the product and its neighbours, if the Recommendation service answers.</summary>
/// <param name="Product">The product.</param>
/// <param name="Recommendations">Up to five neighbours; empty when Recommendation is down.</param>
public sealed record WebProductPage(JsonElement Product, IReadOnlyList<WebProductSummary> Recommendations);

/// <summary>
/// The BFF Web surface of docs/CONTRACTS.md section 2: two aggregating endpoints and the pass-throughs
/// that make the storefront talk to one origin. Browsing is anonymous like Core's catalogue; the cart
/// and the orders need a customer token, which is then forwarded to Core.
/// </summary>
public static class WebBffEndpoints
{
    private const string _prefix = "/bff/web";

    /// <summary>Maps every endpoint of the Web BFF.</summary>
    /// <param name="endpoints">The application's endpoint builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RouteGroupBuilder web = endpoints.MapGroup(_prefix);

        web.MapGet("/home", HomeAsync);
        web.MapGet("/products/{id:guid}", ProductAsync);

        // Two parameters, so the lambda is a route handler and not a RequestDelegate: the IResult a
        // pass-through returns has to reach the response.
        web.MapGet("/products", (HttpContext context, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, "/api/v1/catalog/products", cancellationToken));

        web.MapGet("/search", (HttpContext context, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Search, "/api/v1/search/products", cancellationToken));

        // The catalogue's admin surface is a pass-through as well: the smoke test of docs/TESTING.md
        // section 6 creates its product through the gateway, not around it.
        RouteGroupBuilder admin = endpoints.MapGroup(_prefix).RequireAuthorization(ShopRoles.AdminPolicy);

        admin.MapPost("/products", (HttpContext context, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, "/api/v1/catalog/products", cancellationToken));

        admin.MapPut("/products/{id:guid}", (HttpContext context, Guid id, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, $"/api/v1/catalog/products/{id}", cancellationToken));

        admin.MapDelete("/products/{id:guid}", (HttpContext context, Guid id, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, $"/api/v1/catalog/products/{id}", cancellationToken));

        admin.MapPut("/products/{id:guid}/stock", (HttpContext context, Guid id, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, $"/api/v1/catalog/products/{id}/stock", cancellationToken));

        // Same prefix, second group: the cart and the orders need a customer token, browsing does not.
        RouteGroupBuilder customer = endpoints.MapGroup(_prefix).RequireAuthorization(ShopRoles.CustomerPolicy);

        customer.MapGet("/cart", (HttpContext context, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(context, DownstreamExtensions.Core, "/api/v1/cart", cancellationToken));

        customer.MapPut("/cart/items/{productId:guid}", (HttpContext context, Guid productId, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, $"/api/v1/cart/items/{productId}", cancellationToken));

        customer.MapDelete("/cart/items/{productId:guid}", (HttpContext context, Guid productId, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, $"/api/v1/cart/items/{productId}", cancellationToken));

        customer.MapPost("/cart/discount", (HttpContext context, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, "/api/v1/cart/discount", cancellationToken));

        customer.MapPost("/cart/checkout", (HttpContext context, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, "/api/v1/cart/checkout", cancellationToken));

        customer.MapGet("/orders", (HttpContext context, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(context, DownstreamExtensions.Core, "/api/v1/orders", cancellationToken));

        customer.MapGet("/orders/{id:guid}", (HttpContext context, Guid id, CancellationToken cancellationToken) =>
            DownstreamForwarding.ForwardAsync(
                context, DownstreamExtensions.Core, $"/api/v1/orders/{id}", cancellationToken));

        return endpoints;
    }

    /// <summary>Featured products and the categories the catalogue holds, from one downstream call.</summary>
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
                "/api/v1/catalog/products?page=1&pageSize=12",
                cancellationToken).ConfigureAwait(false);

            if (body is null)
            {
                return DownstreamStatus(status);
            }

            using (body)
            {
                List<WebProductSummary> products = [.. body.RootElement.AsArray("items").Select(Summarize)];

                return Results.Ok(new WebHome(
                    products,
                    [.. products.Select(product => product.Category).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]));
            }
        }
        catch (DownstreamUnavailableException exception)
        {
            return DownstreamForwarding.Unavailable(exception);
        }
    }

    /// <summary>A product and up to five recommendations, where a missing Recommendation service degrades.</summary>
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

        JsonElement product;

        try
        {
            (HttpStatusCode status, JsonDocument? body) = await DownstreamJson.GetAsync(
                factory.CreateClient(DownstreamExtensions.Core),
                $"/api/v1/catalog/products/{id}",
                cancellationToken).ConfigureAwait(false);

            if (body is null)
            {
                return DownstreamStatus(status);
            }

            using (body)
            {
                product = body.RootElement.Clone();
            }
        }
        catch (DownstreamUnavailableException exception)
        {
            return DownstreamForwarding.Unavailable(exception);
        }

        // Recommendation is a nice-to-have: the product page of docs/CONTRACTS.md answers without it.
        List<WebProductSummary> recommendations = [];

        try
        {
            (HttpStatusCode status, JsonDocument? reco) = await DownstreamJson.GetAsync(
                factory.CreateClient(DownstreamExtensions.Recommendation),
                $"/api/v1/recommendations/products/{id}?limit=5",
                cancellationToken).ConfigureAwait(false);

            if (reco is not null)
            {
                using (reco)
                {
                    recommendations = [.. reco.RootElement.AsArray("items").Select(Summarize)];
                }
            }
            else if (status != HttpStatusCode.NotFound)
            {
                // Logged by the resilience handler; the page still renders.
                recommendations = [];
            }
        }
        catch (DownstreamUnavailableException)
        {
            recommendations = [];
        }

        return Results.Ok(new WebProductPage(product, recommendations));
    }

    private static WebProductSummary Summarize(JsonElement product) => new(
        product.AsGuid("productId") == Guid.Empty ? product.AsGuid("id") : product.AsGuid("productId"),
        product.AsString("sku") ?? string.Empty,
        product.AsString("name") ?? string.Empty,
        product.AsString("category") ?? string.Empty,
        product.AsDecimal("price"),
        product.AsString("currency") ?? "VND");

    private static IResult DownstreamStatus(HttpStatusCode status) => status == HttpStatusCode.NotFound
        ? Results.Problem(
            title: "Product not found",
            statusCode: (int)HttpStatusCode.NotFound,
            type: "https://shop.local/problems/product-not-found")
        : Results.Problem(
            title: "Downstream failed",
            statusCode: (int)HttpStatusCode.BadGateway,
            type: "https://shop.local/problems/downstream-failed");
}
