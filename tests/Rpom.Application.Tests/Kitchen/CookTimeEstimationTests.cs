using FluentAssertions;
using Rpom.Application.Kitchen.CookSuggestions;

namespace Rpom.Application.Tests.Kitchen;

public sealed class CookTimeEstimationTests
{
    [Fact]
    public void UsesMedian_WhenEnoughSamples() =>
        CookTimeEstimation.Resolve(new double[] { 2, 4, 6, 8, 10 }, prepMinutes: 99, defaultMinutes: 15, minSamples: 5)
            .Should().Be(6);

    [Fact]
    public void MedianOfEvenCount_AveragesMiddleTwo() =>
        CookTimeEstimation.Resolve(new double[] { 2, 4, 6, 8 }, 99, 15, minSamples: 4).Should().Be(5);

    [Fact]
    public void FallsBackToPrep_WhenTooFewSamples() =>
        CookTimeEstimation.Resolve(new double[] { 5 }, prepMinutes: 12, defaultMinutes: 15, minSamples: 5).Should().Be(12);

    [Fact]
    public void FallsBackToDefault_WhenNoPrep() =>
        CookTimeEstimation.Resolve(Array.Empty<double>(), prepMinutes: null, defaultMinutes: 15, minSamples: 5).Should().Be(15);

    [Fact]
    public void ClampsToAtLeastOne() =>
        CookTimeEstimation.Resolve(Array.Empty<double>(), prepMinutes: 0, defaultMinutes: 0, minSamples: 5).Should().Be(1);
}
