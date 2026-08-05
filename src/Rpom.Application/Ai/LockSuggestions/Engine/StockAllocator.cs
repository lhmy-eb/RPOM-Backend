namespace Rpom.Application.Ai.LockSuggestions.Engine;

public readonly record struct DishDemand(int ItemId, decimal Forecast, decimal QtyPerServing, decimal Price);
public sealed record LockCandidate(int ItemId, decimal ValueDensity, decimal ProjectedConsumption, decimal RevenueShare);
public sealed record AllocationResult(
    IReadOnlyList<LockCandidate> LockCandidates,
    decimal OptimalRevenue, decimal NoActionRevenue, decimal Gain);

/// <summary>
///     Fractional knapsack over one scarce material: serve dishes in descending value density
///     (price per unit of material); dishes receiving zero allocation are lock candidates.
///     Gain compares that against no-action, where stock is consumed pro-rata by natural demand.
///     Conservative on purpose: ignores the whole-cart rejection cascade (spec §3 step 5).
/// </summary>
public static class StockAllocator
{
    public static AllocationResult Allocate(IReadOnlyCollection<DishDemand> dishes, decimal usableQty)
    {
        // Below-floor stock (routine for exactly the ingredients this feature fires on) must not
        // go negative into the math below: a negative usableQty makes fillRatio negative, which
        // makes NoActionRevenue negative, which fabricates a large positive Gain out of thin air.
        // Nothing is sellable below zero, so floor here.
        usableQty = Math.Max(0m, usableQty);

        var valid = dishes.Where(d => d.Forecast > 0 && d.QtyPerServing > 0).ToList();
        decimal totalNeed = valid.Sum(d => d.Forecast * d.QtyPerServing);
        decimal totalRevenue = valid.Sum(d => d.Forecast * d.Price);
        if (valid.Count == 0 || totalNeed <= usableQty)
            return new AllocationResult([], totalRevenue, totalRevenue, 0m);

        // optimal: highest density first
        decimal left = usableQty, optimal = 0m;
        var starved = new List<DishDemand>();
        foreach (var d in valid.OrderByDescending(x => x.Price / x.QtyPerServing))
        {
            decimal need = d.Forecast * d.QtyPerServing;
            if (left <= 0m) { starved.Add(d); continue; }
            decimal got = Math.Min(need, left);
            optimal += got / d.QtyPerServing * d.Price;
            left -= got;
            // got < need here means partial serve (stock ran out mid-dish): still sellable,
            // not a lock candidate — only dishes that hit the left<=0 branch above qualify.
        }

        // no action: everyone eats pro-rata
        decimal fillRatio = usableQty / totalNeed;
        decimal noAction = fillRatio * totalRevenue;

        decimal gain = Math.Max(0m, optimal - noAction);
        var candidates = starved
            .Select(d => new LockCandidate(
                d.ItemId,
                ValueDensity: d.Price / d.QtyPerServing,
                ProjectedConsumption: d.Forecast * d.QtyPerServing,
                RevenueShare: totalRevenue == 0m ? 0m : d.Forecast * d.Price / totalRevenue))
            .ToList();

        // no candidates ⇒ locking does nothing ⇒ gain must read 0
        if (candidates.Count == 0) gain = 0m;
        return new AllocationResult(candidates, optimal, noAction, gain);
    }
}
