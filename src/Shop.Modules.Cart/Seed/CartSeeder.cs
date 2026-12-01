using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shop.BuildingBlocks.Modules;
using Shop.Modules.Cart.Data;

namespace Shop.Modules.Cart.Seed;

/// <summary>
/// Seeds the two discount codes of docs/ARCHITECTURE.md section 4: <c>WELCOME10</c> (10 percent) and
/// <c>SAVE50K</c> (50,000 VND off from a 300,000 VND subtotal). Re-running adds nothing.
/// </summary>
internal sealed partial class CartSeeder(CartDbContext db, ILogger<CartSeeder> logger) : IModuleSeeder
{
    /// <inheritdoc />
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        (string Code, DiscountKind Kind, decimal Value, decimal MinSubtotal)[] rules =
        {
            (Code: "WELCOME10", Kind: DiscountKind.Percent, Value: 10m, MinSubtotal: 0m),
            (Code: "SAVE50K", Kind: DiscountKind.FixedAmount, Value: 50000m, MinSubtotal: 300000m),
        };

        int created = 0;

        foreach ((string code, DiscountKind kind, decimal value, decimal minSubtotal) in rules)
        {
            bool exists = await db.DiscountCodes
                .AnyAsync(entity => entity.Code == code, cancellationToken)
                .ConfigureAwait(false);

            if (exists)
            {
                continue;
            }

            db.DiscountCodes.Add(new DiscountCode
            {
                Code = code,
                Kind = kind,
                Value = value,
                MinSubtotal = minSubtotal,
                Currency = "VND",
            });

            created++;
        }

        if (created > 0)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        LogSeeded(logger, created, rules.Length);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "seed: cart created {Created} discount code(s), {Total} in the seed set")]
    private static partial void LogSeeded(ILogger logger, int created, int total);
}
