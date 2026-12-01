using Shop.Modules.Cart.Data;
using Shop.Modules.Cart.Domain;
using Shouldly;
using Xunit;

namespace Shop.Modules.Cart.Tests;

/// <summary>
/// P3.1: the discount arithmetic, with the boundaries docs/PLAN.md names explicitly (a subtotal of
/// 299,999 does not qualify for SAVE50K, 300,000 does).
/// </summary>
[Trait("Category", "Unit")]
public sealed class DiscountPricingTests
{
    [Fact]
    public void Subtotal_SumsEveryLine()
    {
        PricedLine[] lines = [new(125000m, 2), new(50000m, 1), new(1000m, 3)];

        CartPricing.Subtotal(lines).ShouldBe(303000m);
    }

    [Fact]
    public void Subtotal_EmptyCart_IsZero() => CartPricing.Subtotal([]).ShouldBe(0m);

    [Fact]
    public void Welcome10_TakesTenPercent()
    {
        CartPricing.Discount(DiscountKind.Percent, 10m, 0m, 100000m).ShouldBe(10000m);
    }

    [Fact]
    public void Welcome10_RoundsToTheNearestDong()
    {
        // 10 percent of 33,333 is 3,333.30; money is numeric(18,2) and rounds half away from zero.
        CartPricing.Discount(DiscountKind.Percent, 10m, 0m, 33333m).ShouldBe(3333.30m);
    }

    [Fact]
    public void Save50K_BelowTheThreshold_TakesNothing()
    {
        CartPricing.Discount(DiscountKind.FixedAmount, 50000m, 300000m, 299999m).ShouldBe(0m);
    }

    [Fact]
    public void Save50K_AtTheThreshold_TakesTheFullAmount()
    {
        CartPricing.Discount(DiscountKind.FixedAmount, 50000m, 300000m, 300000m).ShouldBe(50000m);
    }

    [Fact]
    public void Save50K_AboveTheThreshold_TakesTheFullAmount()
    {
        CartPricing.Discount(DiscountKind.FixedAmount, 50000m, 300000m, 950000m).ShouldBe(50000m);
    }

    [Fact]
    public void FixedAmount_NeverTakesMoreThanTheSubtotal()
    {
        CartPricing.Discount(DiscountKind.FixedAmount, 50000m, 0m, 20000m).ShouldBe(20000m);
    }

    [Fact]
    public void Discount_EmptyCart_IsZero()
    {
        CartPricing.Discount(DiscountKind.FixedAmount, 50000m, 0m, 0m).ShouldBe(0m);
    }

    [Theory]
    [InlineData(299999, 0)]
    [InlineData(300000, 50000)]
    public void Total_AfterSave50K_MatchesTheContract(decimal subtotal, decimal expectedDiscount)
    {
        decimal discount = CartPricing.Discount(DiscountKind.FixedAmount, 50000m, 300000m, subtotal);

        discount.ShouldBe(expectedDiscount);
        CartPricing.Total(subtotal, discount).ShouldBe(subtotal - expectedDiscount);
    }
}
