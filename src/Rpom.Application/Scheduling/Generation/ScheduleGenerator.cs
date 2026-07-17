namespace Rpom.Application.Scheduling.Generation;

/// <summary>
///     Pure greedy scheduler (most-constrained-first). No DB access — callers supply data.
///     Fills each (weekday×shift×role) slot with the least-loaded eligible staff passing all
///     hard constraints; leaves a slot empty (StaffAccountId=null) when none qualifies.
/// </summary>
public static class ScheduleGenerator
{
    public sealed record ShiftInfo(TimeOnly BeginTime, TimeOnly EndTime, bool IsNextDay);
    public sealed record SlotRequirement(byte DayOfWeek, int ShiftId, int RoleId, int RequiredCount);
    public sealed record EligibleStaff(int StaffAccountId, int RoleId);
    public sealed record GenerationPolicy(
        int MaxShiftsPerDay, decimal MaxHoursPerWeek, int MaxConsecutiveWorkDays, int MinRestHoursBetweenShifts);
    public sealed record Input(
        DateOnly WeekStartDate,
        IReadOnlyList<SlotRequirement> Requirements,
        IReadOnlyList<EligibleStaff> Staff,
        IReadOnlyDictionary<int, ShiftInfo> Shifts,
        GenerationPolicy Policy);
    public sealed record GeneratedSlot(DateOnly WorkDate, int ShiftId, int RoleId, int? StaffAccountId);

    private sealed class StaffState
    {
        public List<(DateTime Start, DateTime End)> Intervals { get; } = [];
        public double Hours { get; set; }
        public int ShiftCount { get; set; }
        public HashSet<DateOnly> WorkedDates { get; } = [];
        public Dictionary<DateOnly, int> ShiftsPerDay { get; } = [];
    }

    public static IReadOnlyList<GeneratedSlot> Generate(Input input)
    {
        // 1. Expand requirements into individual slots.
        var slots = new List<(DateOnly Date, int ShiftId, int RoleId)>();
        foreach (SlotRequirement r in input.Requirements)
        {
            DateOnly date = input.WeekStartDate.AddDays(r.DayOfWeek - 1);
            for (int i = 0; i < r.RequiredCount; i++)
            {
                slots.Add((date, r.ShiftId, r.RoleId));
            }
        }

        var state = input.Staff.ToDictionary(s => s.StaffAccountId, _ => new StaffState());
        var staffByRole = input.Staff
            .GroupBy(s => s.RoleId)
            .ToDictionary(g => g.Key, g => g.Select(s => s.StaffAccountId).ToList());

        // 2. Most-constrained-first: fewest role-eligible staff first, then deterministic ordering.
        var ordered = slots
            .OrderBy(s => staffByRole.TryGetValue(s.RoleId, out List<int>? c) ? c.Count : 0)
            .ThenBy(s => s.Date).ThenBy(s => s.ShiftId).ThenBy(s => s.RoleId)
            .ToList();

        var result = new List<GeneratedSlot>();
        foreach ((DateOnly date, int shiftId, int roleId) in ordered)
        {
            ShiftInfo shift = input.Shifts[shiftId];
            (DateTime start, DateTime end) = Interval(date, shift);
            double hours = (end - start).TotalHours;

            int? pick = null;
            if (staffByRole.TryGetValue(roleId, out List<int>? candidates))
            {
                pick = candidates
                    .Where(id => CanAssign(state[id], date, start, end, hours, input.Policy))
                    .OrderBy(id => state[id].Hours)
                    .ThenBy(id => state[id].ShiftCount)
                    .ThenBy(id => id)
                    .Cast<int?>()
                    .FirstOrDefault();
            }

            if (pick is int chosen)
            {
                StaffState st = state[chosen];
                st.Intervals.Add((start, end));
                st.Hours += hours;
                st.ShiftCount++;
                st.WorkedDates.Add(date);
                st.ShiftsPerDay[date] = st.ShiftsPerDay.GetValueOrDefault(date) + 1;
            }

            result.Add(new GeneratedSlot(date, shiftId, roleId, pick));
        }

        return result;
    }

    private static (DateTime Start, DateTime End) Interval(DateOnly date, ShiftInfo shift)
    {
        DateTime start = date.ToDateTime(shift.BeginTime);
        DateOnly endDate = shift.IsNextDay ? date.AddDays(1) : date;
        DateTime end = endDate.ToDateTime(shift.EndTime);
        return (start, end);
    }

    private static bool CanAssign(
        StaffState st, DateOnly date, DateTime start, DateTime end, double hours, GenerationPolicy p)
    {
        // C1 max shifts/day
        if (st.ShiftsPerDay.GetValueOrDefault(date) >= p.MaxShiftsPerDay) return false;

        // C2 max hours/week
        if ((decimal)(st.Hours + hours) > p.MaxHoursPerWeek) return false;

        // Overlap + C4 min rest (rest gap between this interval and every existing one)
        var rest = TimeSpan.FromHours(p.MinRestHoursBetweenShifts);
        foreach ((DateTime iStart, DateTime iEnd) in st.Intervals)
        {
            bool overlaps = start < iEnd && iStart < end;
            if (overlaps) return false;
            bool enoughRest = start >= iEnd + rest || iStart >= end + rest;
            if (!enoughRest) return false;
        }

        // C3 max consecutive work days (run length including this date must stay ≤ cap)
        if (ConsecutiveRunWith(st.WorkedDates, date) > p.MaxConsecutiveWorkDays) return false;

        return true;
    }

    private static int ConsecutiveRunWith(HashSet<DateOnly> worked, DateOnly date)
    {
        int run = 1;
        for (DateOnly d = date.AddDays(-1); worked.Contains(d); d = d.AddDays(-1)) run++;
        for (DateOnly d = date.AddDays(1); worked.Contains(d); d = d.AddDays(1)) run++;
        return run;
    }
}
