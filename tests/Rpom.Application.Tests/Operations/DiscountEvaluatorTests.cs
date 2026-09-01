using FluentAssertions;
using Rpom.Application.DiscountPolicies;
using Rpom.Domain.Operations;

namespace Rpom.Application.Tests.Operations;

public class DiscountEvaluatorTests
{
    private static DiscountEvaluator.ConditionSpec T(decimal threshold, string applyType = DiscountApplyType.Percent,
        decimal value = 10m, int? areaId = null)
        => new(threshold, null, null, areaId, applyType, value);

    private static DiscountEvaluator.ConditionSpec Q(int itemId, decimal qtyThreshold, string applyType = DiscountApplyType.Percent,
        decimal value = 10m, int? areaId = null)
        => new(null, itemId, qtyThreshold, areaId, applyType, value);

    private static DiscountEvaluator.ItemBucket B(int itemId, decimal qty, decimal subtotal = 0)
        => new(itemId, qty, subtotal);

    // ---- TICKET_THRESHOLD ----

    [Fact]
    public void TicketThreshold_SubtotalAbove_Matches()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            600_000m, 1, [], new[] { T(500_000m) });
        r.Should().NotBeNull();
        r!.Matches[0].DiscountValue.Should().Be(10m);
    }

    [Fact]
    public void TicketThreshold_SubtotalBelow_NoMatch()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            400_000m, 1, [], new[] { T(500_000m) });
        r.Should().BeNull();
    }

    [Fact]
    public void TicketThreshold_PicksHighestValue()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            600_000m, 1, [], new[] { T(500_000m, value: 5m), T(600_000m, value: 15m) });
        r!.Matches[0].DiscountValue.Should().Be(15m);
    }

    [Fact]
    public void TicketThreshold_MixedApplyTypes_PicksHighestEffectiveAmount()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            1_000_000m, 1, [],
            [
                T(500_000m, DiscountApplyType.Fixed, 100_000m),
                T(1_000_000m, DiscountApplyType.Percent, 15m),
            ]);

        r.Should().NotBeNull();
        r!.Matches[0].ApplyType.Should().Be(DiscountApplyType.Percent);
        r.Matches[0].DiscountValue.Should().Be(15m);
        r.EffectiveDiscountAmount.Should().Be(150_000m);
    }

    [Fact]
    public void TicketThreshold_MixedApplyTypes_FixedCanWin()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            1_000_000m, 1, [],
            [
                T(500_000m, DiscountApplyType.Fixed, 200_000m),
                T(1_000_000m, DiscountApplyType.Percent, 15m),
            ]);

        r.Should().NotBeNull();
        r!.Matches[0].ApplyType.Should().Be(DiscountApplyType.Fixed);
        r.Matches[0].DiscountValue.Should().Be(200_000m);
        r.EffectiveDiscountAmount.Should().Be(200_000m);
    }

    [Fact]
    public void TicketThreshold_FixedEffectiveAmount_IsCappedAtTicketSubtotal()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            200_000m, 1, [], [T(100_000m, DiscountApplyType.Fixed, 300_000m)]);

        r.Should().NotBeNull();
        r!.EffectiveDiscountAmount.Should().Be(200_000m);
    }

    [Fact]
    public void TicketThreshold_AreaScope_MatchOnlyWhenCorrect()
    {
        var conditions = new[] { T(500_000m, areaId: 2) };
        // AreaId 2 != 1 → no match
        DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            600_000m, 1, [], conditions).Should().BeNull();
        // AreaId 2 == 2 → match
        DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            600_000m, 2, [], conditions).Should().NotBeNull();
    }

    // ---- QUANTITY_ITEM ----

    [Fact]
    public void QuantityItem_EnoughQty_Matches()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            0, 1, new[] { B(10, 7m) }, new[] { Q(10, 5m) });
        r.Should().NotBeNull();
    }

    [Fact]
    public void QuantityItem_NotEnoughQty_NoMatch()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            0, 1, new[] { B(10, 3m) }, new[] { Q(10, 5m) });
        r.Should().BeNull();
    }

    [Fact]
    public void QuantityItem_PicksHighestEffectiveAmount()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            0, 1, new[] { B(10, 10m, 1_000m) }, new[] { Q(10, 5m, value: 5m), Q(10, 10m, value: 20m) });
        r!.Matches[0].DiscountValue.Should().Be(20m);
    }

    [Fact]
    public void QuantityItem_MixedApplyTypes_PicksHighestEffectiveAmount()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            1_000_000m, 1, [B(10, 10m, 400_000m), B(20, 10m, 600_000m)],
            [
                Q(10, 5m, DiscountApplyType.Fixed, 100_000m),
                Q(10, 10m, DiscountApplyType.Percent, 15m),
            ]);

        r.Should().NotBeNull();
        r!.Matches[0].ApplyType.Should().Be(DiscountApplyType.Fixed);
        r.Matches[0].DiscountValue.Should().Be(100_000m);
        r.EffectiveDiscountAmount.Should().Be(100_000m);
    }

    [Fact]
    public void QuantityItem_FixedEffectiveAmount_IsCappedAtMatchedItemSubtotal()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            1_000_000m, 1, [B(10, 10m, 200_000m), B(20, 10m, 800_000m)],
            [Q(10, 5m, DiscountApplyType.Fixed, 300_000m)]);

        r.Should().NotBeNull();
        r!.EffectiveDiscountAmount.Should().Be(200_000m);
    }

    // ---- DaysOfWeek ----

    [Fact]
    public void DaysOfWeek_Matches_Proceeds()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, "1,3,5", 3, // Wed
            600_000m, 1, [], new[] { T(500_000m) });
        r.Should().NotBeNull();
    }

    [Fact]
    public void DaysOfWeek_NoMatch_ReturnsNull()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, "1,3,5", 2, // Tue
            600_000m, 1, [], new[] { T(500_000m) });
        r.Should().BeNull();
    }

    [Fact]
    public void DaysOfWeek_Null_AllDaysAllowed()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 7,
            600_000m, 1, [], new[] { T(500_000m) });
        r.Should().NotBeNull();
    }

    // ---- FIXED ----

    [Fact]
    public void FixedAmount_ReturnsApplyTypeFixed()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            600_000m, 1, [], new[] { T(500_000m, applyType: DiscountApplyType.Fixed, value: 50_000m) });
        r.Should().NotBeNull();
        r!.Matches[0].ApplyType.Should().Be(DiscountApplyType.Fixed);
        r.Matches[0].DiscountValue.Should().Be(50_000m);
    }

    // ---- QUANTITY_ITEM multi-match ----

    [Fact]
    public void QuantityItem_TwoItemsMatch_ReturnsBoth()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            505_000m, 1,
            new[] { B(42, 3m, 90_000m), B(77, 2m, 400_000m) },
            new[] { Q(42, 3m, value: 10m), Q(77, 2m, value: 20m) });

        r.Should().NotBeNull();
        r!.Matches.Should().HaveCount(2);
        r.Matches.Should().ContainSingle(m => m.ItemId == 42 && m.EffectiveAmount == 9_000m);
        r.Matches.Should().ContainSingle(m => m.ItemId == 77 && m.EffectiveAmount == 80_000m);
    }

    [Fact]
    public void QuantityItem_EffectiveAmountIsSumOfMatches()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            505_000m, 1,
            new[] { B(42, 3m, 90_000m), B(77, 2m, 400_000m) },
            new[] { Q(42, 3m, value: 10m), Q(77, 2m, value: 20m) });

        r!.EffectiveDiscountAmount.Should().Be(89_000m);
    }

    [Fact]
    public void QuantityItem_TieredConditionsOnSameItem_TakeHighestNotSum()
    {
        // Buying 5 matches both the qty-3 tier and the qty-5 tier. Only the better one counts,
        // otherwise a ladder silently stacks into 25%.
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            200_000m, 1,
            new[] { B(42, 5m, 200_000m) },
            new[] { Q(42, 3m, value: 10m), Q(42, 5m, value: 15m) });

        r!.Matches.Should().ContainSingle();
        r.Matches[0].DiscountValue.Should().Be(15m);
        r.EffectiveDiscountAmount.Should().Be(30_000m);
    }

    [Fact]
    public void QuantityItem_OnlyOneItemMatches_UnchangedBehaviour()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            490_000m, 1,
            new[] { B(42, 1m, 90_000m), B(77, 2m, 400_000m) },
            new[] { Q(42, 3m, value: 10m), Q(77, 2m, value: 20m) });

        r!.Matches.Should().ContainSingle();
        r.Matches[0].ItemId.Should().Be(77);
        r.EffectiveDiscountAmount.Should().Be(80_000m);
    }

    [Fact]
    public void TicketThreshold_StillReturnsExactlyOneMatchWithNullItemId()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            600_000m, 1, [], new[] { T(500_000m, value: 5m), T(600_000m, value: 15m) });

        r!.Matches.Should().ContainSingle();
        r.Matches[0].ItemId.Should().BeNull();
        r.Matches[0].DiscountValue.Should().Be(15m);
        r.EffectiveDiscountAmount.Should().Be(90_000m);
    }
}
