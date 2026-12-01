using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Shop.BuildingBlocks.Auth;
using Shop.Modules.Cart.Commands;
using Shop.Modules.Cart.Contracts;
using Shop.Modules.Cart.Data;
using Shop.Modules.Cart.Domain;
using Shop.Modules.Catalog.PublicApi;
using Wolverine;

namespace Shop.Modules.Cart.Endpoints;

/// <summary>
/// The Cart HTTP surface (docs/CONTRACTS.md section 2): the customer comes from the token's
/// <c>sub</c> claim, the cart appears on first access, and a cart that is checking out rejects every
/// change with <c>409</c>. Checkout itself lands in P3.2.
/// </summary>
internal static class CartEndpoints
{
    private const string _basePath = "/api/v1/cart";

    private const int _maxQuantity = 99;

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RouteGroupBuilder group = endpoints
            .MapGroup(_basePath)
            .RequireAuthorization(ShopRoles.CustomerPolicy);

        group.MapGet("", GetAsync);
        group.MapPut("/items/{productId:guid}", PutItemAsync);
        group.MapDelete("/items/{productId:guid}", DeleteItemAsync);
        group.MapPost("/discount", ApplyDiscountAsync);
        group.MapPost("/checkout", CheckoutAsync);
    }

    private static async Task<IResult> GetAsync(
        HttpContext http,
        CartDbContext db,
        CancellationToken cancellationToken)
    {
        string? customerId = CustomerId(http.User);

        if (customerId is null)
        {
            return Problem(401, "missing-subject", "The access token carries no 'sub' claim.");
        }

        ShoppingCart cart = await CartStore.GetOrCreateAsync(db, customerId, cancellationToken).ConfigureAwait(false);

        return Results.Ok(await ToDtoAsync(cart, db, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<IResult> PutItemAsync(
        Guid productId,
        UpdateCartItemRequest? request,
        HttpContext http,
        CartDbContext db,
        ICatalogQueries catalog,
        CancellationToken cancellationToken)
    {
        string? customerId = CustomerId(http.User);

        if (customerId is null)
        {
            return Problem(401, "missing-subject", "The access token carries no 'sub' claim.");
        }

        if (request?.Quantity is null or < 0 or > _maxQuantity)
        {
            Dictionary<string, string[]> errors = new() { ["quantity"] = [$"quantity must be between 0 and {_maxQuantity}"] };

            return Problem(400, "invalid-request", "The request body is invalid.", errors);
        }

        ShoppingCart cart = await CartStore.GetOrCreateAsync(db, customerId, cancellationToken).ConfigureAwait(false);

        if (cart.Status == CartStatus.CheckingOut)
        {
            return CheckingOut(cart);
        }

        CartItem? line = cart.Items.FirstOrDefault(item => item.ProductId == productId);

        if (request.Quantity == 0)
        {
            if (line is not null)
            {
                db.Items.Remove(line);
            }

            return Results.Ok(await SaveAndLoadAsync(db, cart, cancellationToken).ConfigureAwait(false));
        }

        CatalogProductSummary? product = await catalog
            .FindProductAsync(productId, cancellationToken)
            .ConfigureAwait(false);

        if (product is null)
        {
            return Problem(404, "product-not-found", $"No product with id '{productId}'.");
        }

        if (line is null)
        {
            line = new CartItem
            {
                CartId = cart.Id,
                ProductId = product.ProductId,
                Sku = product.Sku,
                Name = product.Name,
                UnitPrice = product.Price,
                Currency = product.Currency,
                Quantity = request.Quantity.Value,
            };

            db.Items.Add(line);
        }
        else
        {
            // The snapshot is refreshed on every change, so a price edit reaches the cart as soon as
            // the customer touches the line; checkout re-prices anyway.
            line.Sku = product.Sku;
            line.Name = product.Name;
            line.UnitPrice = product.Price;
            line.Currency = product.Currency;
            line.Quantity = request.Quantity.Value;
        }

        return Results.Ok(await SaveAndLoadAsync(db, cart, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<IResult> DeleteItemAsync(
        Guid productId,
        HttpContext http,
        CartDbContext db,
        CancellationToken cancellationToken)
    {
        string? customerId = CustomerId(http.User);

        if (customerId is null)
        {
            return Problem(401, "missing-subject", "The access token carries no 'sub' claim.");
        }

        ShoppingCart cart = await CartStore.GetOrCreateAsync(db, customerId, cancellationToken).ConfigureAwait(false);

        if (cart.Status == CartStatus.CheckingOut)
        {
            return CheckingOut(cart);
        }

        CartItem? line = cart.Items.FirstOrDefault(item => item.ProductId == productId);

        if (line is not null)
        {
            db.Items.Remove(line);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        // Removing a line that is not there is not an error: DELETE stays idempotent.
        return Results.NoContent();
    }

    private static async Task<IResult> ApplyDiscountAsync(
        ApplyDiscountRequest? request,
        HttpContext http,
        CartDbContext db,
        CancellationToken cancellationToken)
    {
        string? customerId = CustomerId(http.User);

        if (customerId is null)
        {
            return Problem(401, "missing-subject", "The access token carries no 'sub' claim.");
        }

        string code = request?.Code?.Trim().ToUpperInvariant() ?? string.Empty;

        if (code.Length == 0)
        {
            Dictionary<string, string[]> errors = new() { ["code"] = ["code is required"] };

            return Problem(400, "invalid-request", "The request body is invalid.", errors);
        }

        ShoppingCart cart = await CartStore.GetOrCreateAsync(db, customerId, cancellationToken).ConfigureAwait(false);

        if (cart.Status == CartStatus.CheckingOut)
        {
            return CheckingOut(cart);
        }

        bool known = await db.DiscountCodes
            .AsNoTracking()
            .AnyAsync(rule => rule.Code == code, cancellationToken)
            .ConfigureAwait(false);

        if (!known)
        {
            return Problem(422, "invalid-discount", $"Discount code '{code}' does not exist.");
        }

        cart.DiscountCode = code;

        return Results.Ok(await SaveAndLoadAsync(db, cart, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<IResult> CheckoutAsync(
        HttpContext http,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        string? customerId = CustomerId(http.User);

        if (customerId is null)
        {
            return Problem(401, "missing-subject", "The access token carries no 'sub' claim.");
        }

        string? key = http.Request.Headers["Idempotency-Key"].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(key))
        {
            Dictionary<string, string[]> errors = new()
            {
                ["Idempotency-Key"] = ["the Idempotency-Key header is required"],
            };

            return Problem(400, "invalid-request", "The request is missing its idempotency key.", errors);
        }

        CheckoutResult result = await bus
            .InvokeAsync<CheckoutResult>(new CheckoutCartCommand(customerId, key.Trim()), cancellationToken)
            .ConfigureAwait(false);

        if (result.Failure is CheckoutFailure.MissingCart or CheckoutFailure.EmptyCart)
        {
            return Problem(422, "empty-cart", "There is nothing to check out.");
        }

        if (result.Failure == CheckoutFailure.ProductUnavailable)
        {
            return Problem(
                422,
                "invalid-cart",
                $"Product '{result.UnavailableProductId}' no longer exists; remove it from the cart.");
        }

        return Results.Accepted(value: new { orderId = result.OrderId });
    }

    /// <summary>
    /// Saves the cart and returns it as the API sees it. The reload goes through a cleared change
    /// tracker, because EF's navigation fixup already owns <c>cart.Items</c> - writing to that list
    /// by hand is how a line gets counted twice.
    /// </summary>
    private static async Task<CartDto> SaveAndLoadAsync(
        CartDbContext db,
        ShoppingCart cart,
        CancellationToken cancellationToken)
    {
        cart.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        db.ChangeTracker.Clear();

        ShoppingCart reloaded = await CartStore.FindAsync(db, cart.CustomerId, cancellationToken).ConfigureAwait(false)
            ?? cart;

        return await ToDtoAsync(reloaded, db, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<CartDto> ToDtoAsync(
        ShoppingCart cart,
        CartDbContext db,
        CancellationToken cancellationToken)
    {
        List<CartItemDto> items = [.. cart.Items
            .OrderBy(item => item.Sku, StringComparer.Ordinal)
            .Select(item => new CartItemDto(
                item.ProductId,
                item.Sku,
                item.Name,
                item.UnitPrice,
                item.Quantity,
                item.UnitPrice * item.Quantity,
                item.Currency))];

        decimal subtotal = CartPricing.Subtotal(items.Select(item => new PricedLine(item.UnitPrice, item.Quantity)));
        decimal discount = 0m;

        if (!string.IsNullOrEmpty(cart.DiscountCode))
        {
            DiscountCode? rule = await db.DiscountCodes
                .AsNoTracking()
                .FirstOrDefaultAsync(entity => entity.Code == cart.DiscountCode, cancellationToken)
                .ConfigureAwait(false);

            if (rule is not null)
            {
                discount = CartPricing.Discount(rule.Kind, rule.Value, rule.MinSubtotal, subtotal);
            }
        }

        string currency = items.Count > 0 ? items[0].Currency : "VND";

        return new CartDto(
            cart.Id,
            cart.Status.ToString(),
            items,
            subtotal,
            cart.DiscountCode,
            discount,
            CartPricing.Total(subtotal, discount),
            currency,
            items.Sum(item => item.Quantity));
    }

    private static string? CustomerId(ClaimsPrincipal user)
    {
        string? subject = user.FindFirst("sub")?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        return string.IsNullOrWhiteSpace(subject) ? null : subject;
    }

    private static IResult CheckingOut(ShoppingCart cart) =>
        Problem(409, "cart-checking-out", $"Cart '{cart.Id}' is checking out and cannot be changed.");

    private static IResult Problem(
        int statusCode,
        string type,
        string title,
        Dictionary<string, string[]>? errors = null)
    {
        Dictionary<string, object?> extensions = [];

        if (errors is not null)
        {
            extensions["errors"] = errors;
        }

        return Results.Problem(
            title: title,
            statusCode: statusCode,
            type: $"https://shop.local/problems/{type}",
            extensions: extensions);
    }
}
