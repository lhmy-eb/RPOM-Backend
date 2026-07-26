namespace Rpom.Domain.Operations;

/// <summary>
///     Time-of-day overlap rules for <see cref="Shift" />. A shift is a recurring daily window; when it
///     crosses midnight (IsNextDay, or End ≤ Begin) it is split into daily arcs so an overnight shift's tail
///     is compared against the following morning correctly. Windows are half-open [Begin, End) — touching at
///     an endpoint (e.g. 14:00–22:00 next to 22:00–06:00) is NOT an overlap. Comparison is full-precision
///     (down to the second/tick) because it operates directly on <see cref="TimeOnly" />.
/// </summary>
public static class ShiftSchedule
{
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    /// <summary>True if the two daily shift windows share any instant, honouring midnight wrap-around.</summary>
    public static bool Overlaps(
        TimeOnly aBegin, TimeOnly aEnd, bool aNextDay,
        TimeOnly bBegin, TimeOnly bEnd, bool bNextDay)
    {
        foreach ((TimeSpan s1, TimeSpan e1) in ToArcs(aBegin, aEnd, aNextDay))
        {
            foreach ((TimeSpan s2, TimeSpan e2) in ToArcs(bBegin, bEnd, bNextDay))
            {
                if (s1 < e2 && s2 < e1)
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    ///     Decompose a shift window into 1..2 linear arcs within a single [00:00, 24:00) day. A window that
    ///     crosses midnight splits into [Begin, 24:00) and [00:00, End).
    /// </summary>
    private static List<(TimeSpan Start, TimeSpan End)> ToArcs(TimeOnly begin, TimeOnly end, bool isNextDay)
    {
        TimeSpan s = begin.ToTimeSpan();
        TimeSpan e = end.ToTimeSpan();

        if (!isNextDay && e > s)
        {
            return [(s, e)];
        }

        var arcs = new List<(TimeSpan, TimeSpan)> { (s, Day) };
        if (e > TimeSpan.Zero)
        {
            arcs.Add((TimeSpan.Zero, e));
        }
        return arcs;
    }
}
