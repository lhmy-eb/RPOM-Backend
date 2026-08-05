using FluentAssertions;
using Rpom.Application.Ai.LockSuggestions.Engine;

namespace Rpom.Application.Tests.Ai.Engine;

public sealed class StockAllocatorTests
{
    // Beef 1.2kg usable. Phở (0.25kg/serving, 100k), Lúc lắc (0.5, 150k), Lẩu (0.9, 90k).
    private static readonly DishDemand[] Dishes =
    [
        new(ItemId: 1, Forecast: 8m, QtyPerServing: 0.25m, Price: 100_000m), // density 400k/kg
        new(2, 4m, 0.5m, 150_000m),                                          // density 300k/kg
        new(3, 2m, 0.9m, 90_000m),                                           // density 100k/kg
    ];

    [Fact] // high-density dishes are served first; the lowest-density dish is starved → lock candidate
    public void AllocatesByValueDensity()
    {
        var r = StockAllocator.Allocate(Dishes, usableQty: 1.2m);
        // Phở needs 2.0kg — takes everything? No: allocation is by dish demand in density order:
        // Phở 8×0.25=2.0 > 1.2 → Phở gets all 1.2, everyone else starved.
        r.LockCandidates.Select(c => c.ItemId).Should().BeEquivalentTo([2, 3]);
    }

    [Fact] // enough for the top two: only the cheapest is locked
    public void LocksOnlyTheStarved()
    {
        var r = StockAllocator.Allocate(Dishes, usableQty: 4.0m); // 2.0 + 2.0 fits Phở + Lúc lắc
        r.LockCandidates.Select(c => c.ItemId).Should().BeEquivalentTo([3]);
    }

    [Fact] // plenty of stock ⇒ no locks, gain 0
    public void NoScarcity_NoLocks_ZeroGain()
    {
        var r = StockAllocator.Allocate(Dishes, usableQty: 100m);
        r.LockCandidates.Should().BeEmpty();
        r.Gain.Should().Be(0m);
    }

    [Fact] // uniform density ⇒ locking cannot beat pro-rata ⇒ gain 0
    public void UniformDensity_ZeroGain()
    {
        var dishes = new DishDemand[]
        {
            new(1, 4m, 0.5m, 100_000m),
            new(2, 4m, 0.5m, 100_000m),
        };
        var r = StockAllocator.Allocate(dishes, usableQty: 2.0m); // need 4.0
        r.Gain.Should().Be(0m);
    }

    [Fact] // gain = optimal revenue − pro-rata revenue, both against the same usable stock
    public void GainIsOptimalMinusProRata()
    {
        var r = StockAllocator.Allocate(Dishes, usableQty: 1.2m);
        // optimal: 1.2kg all to Phở → 4.8 servings × 100k = 480,000 exactly
        // no action: fill ratio = 1.2 / 5.8 = 6/29; revenue = 6/29 × 1,580,000
        // Exact decimal values below were captured from the code's own arithmetic
        // (decimal division/multiplication), not independently rounded.
        r.OptimalRevenue.Should().Be(480_000m);
        r.NoActionRevenue.Should().Be(326896.55172413793103448275859m);
        r.Gain.Should().Be(153103.44827586206896551724141m);
    }

    [Fact] // negative usableQty (stock already below its floor) must not fabricate a positive Gain
           // from a negative fillRatio/NoActionRevenue — clamp to 0 instead
    public void NegativeUsableQty_ClampsToZero_NoFabricatedGain()
    {
        var dish = new DishDemand(1, Forecast: 10m, QtyPerServing: 1m, Price: 100_000m);
        var negative = StockAllocator.Allocate([dish], usableQty: -5m);
        var zero = StockAllocator.Allocate([dish], usableQty: 0m);

        negative.Gain.Should().Be(0m);
        negative.Should().BeEquivalentTo(zero);
    }

    [Fact] // a dish partially served when stock runs out mid-list is NOT a lock candidate;
           // only the dish that gets literally zero (Lẩu here) qualifies
    public void PartialServe_OnlyFullyStarvedIsCandidate()
    {
        var dishes = new DishDemand[]
        {
            new(1, 1m, 0.6m, 180m), // density 300, need 0.6
            new(2, 1m, 0.6m, 120m), // density 200, need 0.6 — gets partial (0.4) then stock runs out
            new(3, 1m, 0.6m, 60m),  // density 100, need 0.6 — gets literally 0
        };
        var r = StockAllocator.Allocate(dishes, usableQty: 1.0m);
        r.LockCandidates.Select(c => c.ItemId).Should().BeEquivalentTo([3]);
    }
}
