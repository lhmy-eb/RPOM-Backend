using FluentAssertions;
using Rpom.Application.Ai.LockSuggestions.Engine;

namespace Rpom.Application.Tests.Ai.Engine;

/// <summary>
///     The horizon runs to the next 06:00 — the end of Ca Đêm, i.e. the business-day edge. That 06:00
///     is a VIETNAMESE wall-clock time while the argument and the result are UTC instants, so every
///     case here is written as "VN time (= UTC instant)". Anchoring the rule to 06:00 UTC instead put
///     the horizon at 13:00 local, which is neither a shift edge nor a restock moment.
/// </summary>
public sealed class HorizonResolverTests
{
    // Vietnam is UTC+7.
    private static readonly DateTime Vn0200On31Jul = new(2026, 7, 30, 19, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Vn0600On31Jul = new(2026, 7, 30, 23, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Vn1500On31Jul = new(2026, 7, 31, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Vn0600On01Aug = new(2026, 7, 31, 23, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Before_six_local_runs_to_this_mornings_six()
        => HorizonResolver.DefaultUntil(Vn0200On31Jul).Should().Be(Vn0600On31Jul);

    [Fact]
    public void Afternoon_runs_to_tomorrow_mornings_six()
        => HorizonResolver.DefaultUntil(Vn1500On31Jul).Should().Be(Vn0600On01Aug);

    [Fact]
    public void Exactly_six_local_runs_to_tomorrow()
        => HorizonResolver.DefaultUntil(Vn0600On31Jul).Should().Be(Vn0600On01Aug);

    [Fact]
    public void Just_after_midnight_local_still_belongs_to_the_night_that_ends_at_six()
    {
        // 00:30 VN on 31/07 — the UTC instant is still 30/07, which is exactly where reading the
        // date off UTC used to send the horizon a day astray.
        var vn0030On31Jul = new DateTime(2026, 7, 30, 17, 30, 0, DateTimeKind.Utc);

        HorizonResolver.DefaultUntil(vn0030On31Jul).Should().Be(Vn0600On31Jul);
    }
}
