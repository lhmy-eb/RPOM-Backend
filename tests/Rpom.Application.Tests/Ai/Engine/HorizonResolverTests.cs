using FluentAssertions;
using Rpom.Application.Ai.LockSuggestions.Engine;

namespace Rpom.Application.Tests.Ai.Engine;

public sealed class HorizonResolverTests
{
    [Fact]
    public void Afternoon_RunsToNextMorning()
        => HorizonResolver.DefaultUntil(new DateTime(2026, 7, 31, 15, 0, 0))
            .Should().Be(new DateTime(2026, 8, 1, 6, 0, 0));

    [Fact]
    public void EarlyMorning_RunsToSameMorning()
        => HorizonResolver.DefaultUntil(new DateTime(2026, 7, 31, 2, 0, 0))
            .Should().Be(new DateTime(2026, 7, 31, 6, 0, 0));

    [Fact]
    public void ExactlySix_RunsToTomorrow()
        => HorizonResolver.DefaultUntil(new DateTime(2026, 7, 31, 6, 0, 0))
            .Should().Be(new DateTime(2026, 8, 1, 6, 0, 0));
}
