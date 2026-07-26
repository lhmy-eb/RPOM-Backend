using FluentAssertions;
using Rpom.Application.Scheduling;

namespace Rpom.Application.Tests.Scheduling;

public sealed class WeeklyMomentTests
{
    [Fact]
    public void Parse_MonMidnight()
    {
        var m = WeeklyMoment.Parse("MON 00:00");
        m.DayOfWeek.Should().Be(DayOfWeek.Monday);
        m.TimeOfDay.Should().Be(new TimeOnly(0, 0));
    }

    [Fact]
    public void MomentInWeekOf_ReturnsCorrectDateTime()
    {
        // Week of Mon 2026-07-20; "SAT 18:00" → 2026-07-25 18:00.
        var m = WeeklyMoment.Parse("SAT 18:00");
        DateTime moment = m.MomentInWeekOf(new DateOnly(2026, 7, 20));
        moment.Should().Be(new DateTime(2026, 7, 25, 18, 0, 0));
    }

    [Fact]
    public void MomentInWeekOf_Sunday_IsLastDayOfWeek()
    {
        // Sunday must map to Monday+6, not Monday-1 (guards the ISO offset formula).
        var m = WeeklyMoment.Parse("SUN 23:30");
        m.MomentInWeekOf(new DateOnly(2026, 7, 20)).Should().Be(new DateTime(2026, 7, 26, 23, 30, 0));
    }

    [Fact]
    public void Parse_Invalid_Throws()
    {
        Action act = () => WeeklyMoment.Parse("garbage");
        act.Should().Throw<FormatException>();
    }
}
