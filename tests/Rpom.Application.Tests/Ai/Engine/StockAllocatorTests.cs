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
        // optimal: 1.2kg all to Phở → 4.8 servings → 480k
        // no action: fill ratio = 1.2 / (2.0+2.0+1.8=5.8) ≈ 0.2069
        //   revenue = 0.2069 × (8×100k + 4×150k + 2×90k = 1,580k) ≈ 326.9k
        r.OptimalRevenue.Should().BeApproximately(480_000m, 1m);
        r.NoActionRevenue.Should().BeApproximately(326_897m, 1_000m);
        r.Gain.Should().BeApproximately(153_103m, 1_000m);
    }
}
