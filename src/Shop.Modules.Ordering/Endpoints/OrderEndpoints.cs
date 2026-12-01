using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Shop.BuildingBlocks.Auth;
using Shop.Modules.Ordering.Contracts;
using Shop.Modules.Ordering.Data;

namespace Shop.Modules.Ordering.Endpoints;

/// <summary>
/// The two read endpoints of <c>docs/CONTRACTS.md</c> section 2. An order is only visible to the
/// customer who placed it, and <c>GET /orders/{id}</c> answers 404 until the order exists, because
/// checkout is asynchronous and clients poll for it.
/// </summary>
internal static class OrderEndpoints
{
    private const string _basePath = "/api/v1/orders";

    private const int _maxPageSize = 50;

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RouteGroupBuilder group = endpoints
            .MapGroup(_basePath)
            .RequireAuthorization(ShopRoles.CustomerPolicy);

        group.MapGet("", ListAsync);
        group.MapGet("/{id:guid}", GetAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext http,
        OrderingDbContext db,
        CancellationToken cancellationToken,
        int page = 1,
        int pageSize = 20)
    {
        string? customerId = CustomerId(http.User);

        if (customerId is null)
        {
            return Results.Problem(
                title: "The access token carries no 'sub' claim.",
                statusCode: StatusCodes.Status401Unauthorized,
                type: "https://shop.local/problems/missing-subject");
        }

        int currentPage = page < 1 ? 1 : page;
        int size = pageSize is < 1 or > _maxPageSize ? 20 : pageSize;

        IQueryable<Order> query = db.Orders
            .AsNoTracking()
            .Include(order => order.Lines)
            .Where(order => order.CustomerId == customerId);

        int total = await query.CountAsync(cancellationToken).ConfigureAwait(false);

        List<Order> orders = await query
            .OrderByDescending(order => order.CreatedAt)
            .ThenByDescending(order => order.Id)
            .Skip((currentPage - 1) * size)
            .Take(size)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(new OrderPage(
            [.. orders.Select(ToDto)],
            total,
            currentPage,
            size));
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        HttpContext http,
        OrderingDbContext db,
        CancellationToken cancellationToken)
    {
        string? customerId = CustomerId(http.User);

        if (customerId is null)
        {
            return Results.Problem(
                title: "The access token carries no 'sub' claim.",
                statusCode: StatusCodes.Status401Unauthorized,
                type: "https://shop.local/problems/missing-subject");
        }

        Order? order = await db.Orders
            .AsNoTracking()
            .Include(candidate => candidate.Lines)
            .FirstOrDefaultAsync(
                candidate => candidate.Id == id && candidate.CustomerId == customerId,
                cancellationToken)
            .ConfigureAwait(false);

        return order is null
            ? Results.Problem(
                title: $"No order with id '{id}'.",
                statusCode: StatusCodes.Status404NotFound,
                type: "https://shop.local/problems/order-not-found")
            : Results.Ok(ToDto(order));
    }

    private static OrderDto ToDto(Order order) => new(
        order.Id,
        order.Status.ToString(),
        order.CancelReason,
        [.. order.Lines
            .OrderBy(line => line.ProductId)
            .Select(line => new OrderLineDto(line.ProductId, line.Quantity, line.UnitPrice))],
        order.Subtotal,
        order.DiscountAmount,
        order.Total,
        order.Currency,
        order.CreatedAt);

    private static string? CustomerId(ClaimsPrincipal user)
    {
        string? subject = user.FindFirst("sub")?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        return string.IsNullOrWhiteSpace(subject) ? null : subject;
    }
}
