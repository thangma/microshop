using Microsoft.EntityFrameworkCore;
using Shop.BuildingBlocks.Auth;
using Shop.Services.Payment.Contracts;
using Shop.Services.Payment.Data;
using Shop.Services.Payment.Mock;

namespace Shop.Services.Payment.Endpoints;

/// <summary>The mock control surface of <c>docs/CONTRACTS.md</c> section 2: behavior and payment state.</summary>
internal static class PaymentEndpoints
{
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/v1/payment").WithTags("Payment");

        group.MapGet("/mock/behavior", GetBehaviorAsync).RequireAuthorization(ShopRoles.AdminPolicy);
        group.MapPut("/mock/behavior", SetBehaviorAsync).RequireAuthorization(ShopRoles.AdminPolicy);
        group.MapGet("/payments/{orderId:guid}", GetPaymentAsync).RequireAuthorization(ShopRoles.AdminPolicy);
    }

    private static IResult GetBehaviorAsync(MockPaymentBehaviorStore behavior) =>
        Results.Ok(ToDto(behavior.Current));

    private static IResult SetBehaviorAsync(
        UpdateMockBehaviorRequest request,
        MockPaymentBehaviorStore behavior)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(behavior);

        Dictionary<string, string[]> errors = [];

        if (!TryParse(request.Mode, out MockMode mode))
        {
            errors["mode"] = ["mode must be one of success, fail, timeout, random"];
        }

        double failRate = request.FailRate ?? 0;

        if (failRate is < 0 or > 1)
        {
            errors["failRate"] = ["failRate must be between 0 and 1"];
        }

        int delayMs = request.DelayMs ?? 0;

        if (delayMs is < 0 or > 60000)
        {
            errors["delayMs"] = ["delayMs must be between 0 and 60000"];
        }

        if (errors.Count > 0)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-request", "The request body is invalid.", errors);
        }

        var updated = new MockPaymentBehavior(mode, failRate, delayMs);

        behavior.Set(updated);

        return Results.Ok(ToDto(updated));
    }

    private static async Task<IResult> GetPaymentAsync(
        Guid orderId,
        PaymentDbContext db,
        CancellationToken cancellationToken)
    {
        PaymentRecord? payment = await db.Payments
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.OrderId == orderId, cancellationToken)
            .ConfigureAwait(false);

        return payment is null
            ? Problem(StatusCodes.Status404NotFound, "payment-not-found", $"No payment for order '{orderId}'.")
            : Results.Ok(new PaymentStateDto(
                payment.OrderId,
                payment.PaymentId,
                payment.State.ToString(),
                payment.Amount,
                payment.Currency,
                payment.Reason));
    }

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

    private static MockBehaviorDto ToDto(MockPaymentBehavior behavior) =>
        new(behavior.Mode.ToString().ToLowerInvariant(), behavior.FailRate, behavior.DelayMs);

    private static bool TryParse(string? mode, out MockMode parsed)
    {
        parsed = MockMode.Success;

        if (string.IsNullOrWhiteSpace(mode))
        {
            return false;
        }

        foreach (MockMode candidate in Enum.GetValues<MockMode>())
        {
            if (string.Equals(candidate.ToString(), mode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                parsed = candidate;

                return true;
            }
        }

        return false;
    }
}
