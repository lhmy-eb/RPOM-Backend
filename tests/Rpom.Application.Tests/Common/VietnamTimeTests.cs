using FluentAssertions;
using Rpom.Application.Common;
using Xunit;

namespace Rpom.Application.Tests.Common;

/// <summary>
///     The one conversion the whole system leans on. Every case below is a moment where reading the
///     UTC value directly gives a different — and wrong — answer.
/// </summary>
public class VietnamTimeTests
{
    private static DateTime Utc(int y, int m, int d, int hh, int mm = 0) =>
        new(y, m, d, hh, mm, 0, DateTimeKind.Utc);

    [Fact]
    public void The_zone_resolves()
    {
        // Fails loudly on a container without tz data rather than silently reporting UTC.
        VietnamTime.Zone.BaseUtcOffset.Should().Be(TimeSpan.FromHours(7));
    }

    [Fact]
    public void After_midnight_local_the_date_is_already_tomorrow_in_Vietnam()
    {
        // 01:30 on 30/08 local — the instant is still 29/08 in UTC.
        DateTime utc = Utc(2026, 8, 29, 18, 30);

        VietnamTime.DateOf(utc).Should().Be(new DateOnly(2026, 8, 30));
        DateOnly.FromDateTime(utc).Should().Be(new DateOnly(2026, 8, 29), "that is the trap being avoided");
    }

    [Fact]
    public void Time_of_day_is_local_wall_clock()
    {
        VietnamTime.TimeOf(Utc(2026, 8, 29, 12, 0)).Should().Be(new TimeOnly(19, 0));
    }

    [Fact]
    public void Day_of_week_follows_the_local_date()
    {
        // 30/08/2026 is a Sunday; 01:30 local is still Saturday in UTC.
        VietnamTime.IsoDayOfWeek(Utc(2026, 8, 29, 18, 30)).Should().Be(7);
        VietnamTime.IsoDayOfWeek(Utc(2026, 8, 29, 12, 0)).Should().Be(6);
    }

    [Fact]
    public void A_local_date_and_time_maps_back_to_its_instant()
    {
        VietnamTime.ToUtc(new DateOnly(2026, 8, 30), new TimeOnly(1, 30))
            .Should().Be(Utc(2026, 8, 29, 18, 30));
    }

    [Fact]
    public void A_local_day_starts_at_17_00_the_previous_day_in_UTC()
    {
        (DateTime start, DateTime end) = VietnamTime.UtcRange(new DateOnly(2026, 8, 30));

        start.Should().Be(Utc(2026, 8, 29, 17, 0));
        end.Should().Be(Utc(2026, 8, 30, 17, 0));
        (end - start).Should().Be(TimeSpan.FromDays(1));
    }

    [Fact]
    public void Round_trip_is_stable_across_the_whole_day()
    {
        var date = new DateOnly(2026, 8, 30);
        for (int hour = 0; hour < 24; hour++)
        {
            var time = new TimeOnly(hour, 0);
            DateTime utc = VietnamTime.ToUtc(date, time);

            VietnamTime.DateOf(utc).Should().Be(date, "hour {0} must stay on its local day", hour);
            VietnamTime.TimeOf(utc).Should().Be(time);
        }
    }
}
