namespace Rpom.Application.Reservation;

/// <summary>
///     Pure hold-window math. window = [TargetTime - preBuffer, TargetTime + grace].
///     Used by Create (overlap), List (phase + lazy-expire), FloorPlan + Projection (held).
/// </summary>
public static class ReservationWindow
{
    public static (DateTime Start, DateTime End) Compute(DateTime target, int preBufferMinutes, int graceMinutes)
        => (target.AddMinutes(-preBufferMinutes), target.AddMinutes(graceMinutes));

    public static bool IsHeld(DateTime target, int preBufferMinutes, int graceMinutes, DateTime now)
    {
        (DateTime start, DateTime end) = Compute(target, preBufferMinutes, graceMinutes);
        return start <= now && now <= end;
    }

    /// <summary>
    ///     True when the two target times' hold windows intersect over a non-zero span (interval
    ///     overlap, BR-R1). Boundaries are EXCLUSIVE: windows that merely touch at a single instant
    ///     (e.g. [8:30,9:30] vs [7:30,8:30], sharing only 8:30) do NOT count as contention — the
    ///     earlier hold has released exactly when the later one begins. This keeps the floor-plan
    ///     projection from flagging a 9:00 booking for a query at 8:00 / 10:00 (exactly pre+grace away).
    /// </summary>
    public static bool Overlaps(DateTime targetA, DateTime targetB, int preBufferMinutes, int graceMinutes)
    {
        (DateTime aStart, DateTime aEnd) = Compute(targetA, preBufferMinutes, graceMinutes);
        (DateTime bStart, DateTime bEnd) = Compute(targetB, preBufferMinutes, graceMinutes);
        return aStart < bEnd && bStart < aEnd;
    }

    /// <summary>Derived UI phase of a BOOKED reservation: PENDING | HOLDING | EXPIRED.</summary>
    public static string Phase(DateTime target, int preBufferMinutes, int graceMinutes, DateTime now)
    {
        (DateTime start, DateTime end) = Compute(target, preBufferMinutes, graceMinutes);
        if (now < start) return "PENDING";
        return now <= end ? "HOLDING" : "EXPIRED";
    }
}
