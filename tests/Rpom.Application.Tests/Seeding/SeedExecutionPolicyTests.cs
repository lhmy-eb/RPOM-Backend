using FluentAssertions;
using Rpom.Infrastructure.Database.Seeding;

namespace Rpom.Application.Tests.Seeding;

public sealed class SeedExecutionPolicyTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void PresentationBaseline_ReturnsExplicitDecision(bool enabled, bool expected)
    {
        SeedExecutionPolicy.ShouldRunPresentation(enabled).Should().Be(expected);
    }

    [Fact]
    public void SeedOptions_PresentationBaseline_DefaultsToFalse()
    {
        new SeedOptions().PresentationBaseline.Should().BeFalse();
    }

    [Fact]
    public void SeedOptions_PresentationReportHistory_DefaultsToFalse()
    {
        new SeedOptions().PresentationReportHistory.Should().BeFalse();
    }

    [Theory]
    [InlineData("Development", true, true)]
    [InlineData("Development", false, false)]
    [InlineData("Staging", true, true)]
    [InlineData("Staging", false, false)]
    public void NonProduction_ReturnsConfiguredDemoDecision(
        string environment, bool enabled, bool expected)
    {
        SeedExecutionPolicy.ShouldRunDemo(environment, enabled).Should().Be(expected);
    }

    [Fact]
    public void Production_WithDemoEnabled_FailsFast()
    {
        Action act = () => SeedExecutionPolicy.ShouldRunDemo("Production", true);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Seed:Demo=true*Production*");
    }

    [Fact]
    public void Production_WithDemoDisabled_DoesNotRunDemo()
    {
        SeedExecutionPolicy.ShouldRunDemo("Production", false).Should().BeFalse();
    }

    [Fact]
    public void Resolve_ProductionWithBothFlags_FailsBeforeApprovingPresentation()
    {
        Action act = () => SeedExecutionPolicy.Resolve(
            "Production", demoEnabled: true, presentationEnabled: true,
            presentationReportHistoryEnabled: true);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Seed:Demo=true*Production*");
    }

    [Fact]
    public void Resolve_ProductionWithPresentationOnly_RunsPresentationWithoutDemo()
    {
        SeedExecutionPolicy.Resolve("Production", demoEnabled: false, presentationEnabled: true)
            .Should().Be((true, false, false));
    }

    [Fact]
    public void Resolve_ProductionWithReportHistoryOnly_RunsReportHistoryWithoutDemo()
    {
        SeedExecutionPolicy.Resolve(
                "Production", demoEnabled: false, presentationEnabled: false,
                presentationReportHistoryEnabled: true)
            .Should().Be((false, true, false));
    }
}
