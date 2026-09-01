using FluentAssertions;
using Rpom.Application.Cashier.Pricing;
using Rpom.Application.DiscountPolicies;
using Rpom.Domain.Operations;
using Xunit;

namespace Rpom.Application.Tests.Pricing;

public sealed class DiscountResolverTests
{
    private static DiscountResolver.PolicySpec TicketThresholdFixed(decimal threshold, decimal amount) =>
        new(DiscountType.TicketThreshold, DaysOfWeek: null,
            new[] { new DiscountEvaluator.ConditionSpec(threshold, null, null, null, DiscountApplyType.Fixed, amount) });

    private static DiscountResolver.PolicySpec TicketThresholdPercent(decimal threshold, decimal percent) =>
        new(DiscountType.TicketThreshold, DaysOfWeek: null,
            new[] { new DiscountEvaluator.ConditionSpec(threshold, null, null, null, DiscountApplyType.Percent, percent) });

    private static DiscountResolver.PolicySpec QuantityItem(
        int itemId, decimal quantity, string applyType, decimal value) =>
        new(DiscountType.QuantityItem, DaysOfWeek: null,
            new[]
            {
                new DiscountEvaluator.ConditionSpec(
                    null, itemId, quantity, null, applyType, value),
            });

    private static DiscountResolver.PolicySpec QuantityItems(
        params (int ItemId, decimal Quantity, string ApplyType, decimal Value)[] rows) =>
        new(DiscountType.QuantityItem, DaysOfWeek: null,
            rows.Select(r => new DiscountEvaluator.ConditionSpec(
                null, r.ItemId, r.Quantity, null, r.ApplyType, r.Value)).ToList());

    [Fact]
    public void FixedTicketDiscount_DerivesPercentFromCurrentSubtotal()
    {
        var r = DiscountResolver.Resolve(
            TicketThresholdFixed(200_000m, 100_000m),
            today: 1, ticketSubtotal: 250_000m, ticketAreaId: 1, buckets: []);

        r.Applies.Should().BeTrue();
        r.TicketDiscountPercent.Should().BeApproximately(40m, 0.0001m);
        r.LineDiscountPercentByItem.Should().BeEmpty();
    }

    [Fact]
    public void FixedTicketDiscount_TracksSubtotal_PercentShrinksAsBillGrows()
    {
        var r = DiscountResolver.Resolve(
            TicketThresholdFixed(200_000m, 100_000m),
            today: 1, ticketSubtotal: 500_000m, ticketAreaId: 1, buckets: []);

        r.TicketDiscountPercent.Should().BeApproximately(20m, 0.0001m);
    }

    [Fact]
    public void BelowThreshold_DoesNotApply()
    {
        var r = DiscountResolver.Resolve(
            TicketThresholdFixed(200_000m, 100_000m),
            today: 1, ticketSubtotal: 150_000m, ticketAreaId: 1, buckets: []);

        r.Applies.Should().BeFalse();
    }

    [Fact]
    public void PercentTicketDiscount_UsedDirectly()
    {
        var r = DiscountResolver.Resolve(
            TicketThresholdPercent(200_000m, 10m),
            today: 1, ticketSubtotal: 300_000m, ticketAreaId: 1, buckets: []);

        r.TicketDiscountPercent.Should().Be(10m);
    }

    [Fact]
    public void PercentCappedAt100()
    {
        var r = DiscountResolver.Resolve(
            TicketThresholdFixed(100_000m, 300_000m),
            today: 1, ticketSubtotal: 200_000m, ticketAreaId: 1, buckets: []);

        r.TicketDiscountPercent.Should().Be(100m);
    }

    [Fact]
    public void FixedItemDiscount_DerivesPercentFromMatchedItemSubtotal()
    {
        var r = DiscountResolver.Resolve(
            QuantityItem(10, 2m, DiscountApplyType.Fixed, 100_000m),
            today: 1, ticketSubtotal: 1_000_000m, ticketAreaId: 1,
            buckets:
            [
                new DiscountEvaluator.ItemBucket(10, 5m, 500_000m),
                new DiscountEvaluator.ItemBucket(20, 5m, 500_000m),
            ]);

        r.Applies.Should().BeTrue();
        r.LineDiscountPercentByItem[10].Should().Be(20m);
    }

    [Fact]
    public void PercentItemDiscount_UsedDirectly()
    {
        var r = DiscountResolver.Resolve(
            QuantityItem(10, 2m, DiscountApplyType.Percent, 15m),
            today: 1, ticketSubtotal: 1_000_000m, ticketAreaId: 1,
            buckets: [new DiscountEvaluator.ItemBucket(10, 5m, 500_000m)]);

        r.Applies.Should().BeTrue();
        r.LineDiscountPercentByItem[10].Should().Be(15m);
    }

    [Fact]
    public void QuantityItem_TwoMatchingItems_EachGetsItsOwnPercent()
    {
        var r = DiscountResolver.Resolve(
            QuantityItems(
                (42, 3m, DiscountApplyType.Percent, 10m),
                (77, 2m, DiscountApplyType.Percent, 20m)),
            today: 1, ticketSubtotal: 505_000m, ticketAreaId: 1,
            buckets:
            [
                new DiscountEvaluator.ItemBucket(42, 3m, 90_000m),
                new DiscountEvaluator.ItemBucket(77, 2m, 400_000m),
            ]);

        r.Applies.Should().BeTrue();
        r.TicketDiscountPercent.Should().Be(0m);
        r.LineDiscountPercentByItem.Should().HaveCount(2);
        r.LineDiscountPercentByItem[42].Should().Be(10m);
        r.LineDiscountPercentByItem[77].Should().Be(20m);
    }

    [Fact]
    public void QuantityItem_FixedAmount_DerivedAgainstThatItemsOwnSubtotal()
    {
        var r = DiscountResolver.Resolve(
            QuantityItems(
                (42, 3m, DiscountApplyType.Fixed, 9_000m),
                (77, 2m, DiscountApplyType.Fixed, 40_000m)),
            today: 1, ticketSubtotal: 490_000m, ticketAreaId: 1,
            buckets:
            [
                new DiscountEvaluator.ItemBucket(42, 3m, 90_000m),
                new DiscountEvaluator.ItemBucket(77, 2m, 400_000m),
            ]);

        r.LineDiscountPercentByItem[42].Should().BeApproximately(10m, 0.0001m);
        r.LineDiscountPercentByItem[77].Should().BeApproximately(10m, 0.0001m);
    }

    [Fact]
    public void QuantityItem_FixedAboveItemSubtotal_CappedPerItemAt100()
    {
        var r = DiscountResolver.Resolve(
            QuantityItems(
                (42, 3m, DiscountApplyType.Fixed, 500_000m),
                (77, 2m, DiscountApplyType.Percent, 20m)),
            today: 1, ticketSubtotal: 490_000m, ticketAreaId: 1,
            buckets:
            [
                new DiscountEvaluator.ItemBucket(42, 3m, 90_000m),
                new DiscountEvaluator.ItemBucket(77, 2m, 400_000m),
            ]);

        r.LineDiscountPercentByItem[42].Should().Be(100m);
        r.LineDiscountPercentByItem[77].Should().Be(20m);
    }

    [Fact]
    public void TicketThreshold_LeavesTheItemMapEmpty()
    {
        var r = DiscountResolver.Resolve(
            TicketThresholdPercent(200_000m, 10m),
            today: 1, ticketSubtotal: 250_000m, ticketAreaId: 1, buckets: []);

        r.Applies.Should().BeTrue();
        r.TicketDiscountPercent.Should().Be(10m);
        r.LineDiscountPercentByItem.Should().BeEmpty();
    }
}
