namespace Rpom.Application.Scheduling;

/// <summary>
///     Pure, DB-free evaluation of the non-blocking warnings raised when a staff is placed on one shift
///     slot: staff validity, role fit, and the same C1–C4 policy the greedy generator enforces (max
///     shifts/day, max hours/week, min rest between shifts, max consecutive days) plus hard overlap.
///     Manager owns the decision (§5) — everything here is advisory, nothing blocks.
/// </summary>
internal static class AssignmentConstraintWarnings
{
    public const string SeverityError = "ERROR";
    public const string SeverityWarning = "WARNING";

    public sealed record Warning(string Code, string Severity, string Message);

    public sealed record Policy(
        int MaxShiftsPerDay, decimal MaxHoursPerWeek, int MaxConsecutiveWorkDays, int MinRestHoursBetweenShifts);

    /// <summary>One shift the staff already works (or the target slot) within the same schedule week.</summary>
    public sealed record Slot(DateOnly WorkDate, TimeOnly BeginTime, TimeOnly EndTime, bool IsNextDay);

    /// <param name="staffOtherSlots">The staff's OTHER assignments in the same schedule (target slot excluded).</param>
    public static IReadOnlyList<Warning> Evaluate(
        bool staffValid, bool roleMatches, Slot target, IReadOnlyList<Slot> staffOtherSlots, Policy policy)
    {
        var warnings = new List<Warning>();

        if (!staffValid)
        {
            warnings.Add(new Warning(
                "STAFF_INVALID", SeverityError,
                "Nhân viên không hợp lệ (không tồn tại/không hoạt động/bị khoá)."));
            return warnings;
        }

        if (!roleMatches)
        {
            warnings.Add(new Warning(
                "ROLE_MISMATCH", SeverityError, "Nhân viên không đúng vị trí (role) của ô này."));
        }

        (DateTime targetStart, DateTime targetEnd) = Interval(target);
        double targetHours = (targetEnd - targetStart).TotalHours;
        var rest = TimeSpan.FromHours(policy.MinRestHoursBetweenShifts);

        double existingHours = 0;
        int sameDayCount = 0;
        bool overlap = false;
        bool restViolation = false;
        var workedDates = new HashSet<DateOnly>();

        foreach (Slot s in staffOtherSlots)
        {
            (DateTime iStart, DateTime iEnd) = Interval(s);
            existingHours += (iEnd - iStart).TotalHours;
            workedDates.Add(s.WorkDate);
            if (s.WorkDate == target.WorkDate)
            {
                sameDayCount++;
            }

            if (targetStart < iEnd && iStart < targetEnd)
            {
                overlap = true;
            }
            else if (!(targetStart >= iEnd + rest || iStart >= targetEnd + rest))
            {
                restViolation = true;
            }
        }

        if (overlap)
        {
            warnings.Add(new Warning(
                "SHIFT_OVERLAP", SeverityError, "Trùng giờ với một ca khác của nhân viên."));
        }
        else if (restViolation)
        {
            warnings.Add(new Warning(
                "MIN_REST", SeverityWarning,
                $"Không đủ thời gian nghỉ tối thiểu {policy.MinRestHoursBetweenShifts} giờ giữa hai ca."));
        }

        if (sameDayCount + 1 > policy.MaxShiftsPerDay)
        {
            warnings.Add(new Warning(
                "MAX_SHIFTS_PER_DAY", SeverityWarning,
                $"Vượt số ca tối đa {policy.MaxShiftsPerDay} trong một ngày."));
        }

        decimal projectedHours = (decimal)(existingHours + targetHours);
        if (projectedHours > policy.MaxHoursPerWeek)
        {
            warnings.Add(new Warning(
                "MAX_HOURS_PER_WEEK", SeverityWarning,
                $"Vượt tổng giờ làm tối đa {policy.MaxHoursPerWeek} giờ/tuần (dự kiến {projectedHours:0.#} giờ)."));
        }

        workedDates.Add(target.WorkDate);
        if (ConsecutiveRunWith(workedDates, target.WorkDate) > policy.MaxConsecutiveWorkDays)
        {
            warnings.Add(new Warning(
                "MAX_CONSECUTIVE_DAYS", SeverityWarning,
                $"Vượt số ngày làm liên tiếp tối đa {policy.MaxConsecutiveWorkDays} ngày."));
        }

        return warnings;
    }

    private static (DateTime Start, DateTime End) Interval(Slot s)
    {
        DateTime start = s.WorkDate.ToDateTime(s.BeginTime);
        DateOnly endDate = s.IsNextDay ? s.WorkDate.AddDays(1) : s.WorkDate;
        return (start, endDate.ToDateTime(s.EndTime));
    }

    private static int ConsecutiveRunWith(HashSet<DateOnly> worked, DateOnly date)
    {
        int run = 1;
        for (DateOnly d = date.AddDays(-1); worked.Contains(d); d = d.AddDays(-1)) run++;
        for (DateOnly d = date.AddDays(1); worked.Contains(d); d = d.AddDays(1)) run++;
        return run;
    }
}
