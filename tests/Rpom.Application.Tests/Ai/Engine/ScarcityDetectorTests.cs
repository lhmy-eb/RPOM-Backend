using FluentAssertions;
using Rpom.Application.Ai.LockSuggestions.Engine;

namespace Rpom.Application.Tests.Ai.Engine;

public sealed class ScarcityDetectorTests
{
    private static readonly BomEntry[] Bom = [new(DishId: 1, MaterialId: 10, QtyPerServing: 0.3m)];

    [Fact] // required > usable ⇒ at risk, with the floor applied (usable = 3.2 − 2.0 = 1.2)
    public void DetectsShortfallAgainstFloor()
    {
        var stocks = new[] { new MaterialStock(MaterialId: 10, CurrentQty: 3.2m, Threshold: 2.0m) };
        var demand = new Dictionary<int, decimal> { [1] = 10m }; // needs 3.0
        var risks = ScarcityDetector.Detect(demand, Bom, stocks);
        risks.Should().ContainSingle();
        risks[0].Should().BeEquivalentTo(new ScarceMaterial(10, UsableQty: 1.2m, RequiredQty: 3.0m, ShortfallQty: 1.8m));
    }

    [Fact] // no threshold ⇒ floor is 0
    public void NullThreshold_FloorsAtZero()
    {
        var stocks = new[] { new MaterialStock(10, 3.2m, Threshold: null) };
        var demand = new Dictionary<int, decimal> { [1] = 10m };
        ScarcityDetector.Detect(demand, Bom, stocks).Should().BeEmpty(); // usable 3.2 ≥ required 3.0
    }

    [Fact] // enough stock ⇒ silence
    public void NoShortfall_NoRisk()
    {
        var stocks = new[] { new MaterialStock(10, 100m, 2m) };
        var demand = new Dictionary<int, decimal> { [1] = 10m };
        ScarcityDetector.Detect(demand, Bom, stocks).Should().BeEmpty();
    }
}
