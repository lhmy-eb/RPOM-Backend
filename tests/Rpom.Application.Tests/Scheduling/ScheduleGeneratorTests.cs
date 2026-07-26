using FluentAssertions;
using Rpom.Application.Scheduling.Generation;

namespace Rpom.Application.Tests.Scheduling;

public sealed class ScheduleGeneratorTests
{
    private static readonly DateOnly Mon = new(2026, 7, 20); // a Monday

    // Morning 06:00–14:00 (8h), Night 22:00–06:00 next day (8h)
    private static ScheduleGenerator.ShiftInfo Morning => new(new TimeOnly(6, 0), new TimeOnly(14, 0), false);
    private static ScheduleGenerator.ShiftInfo Night => new(new TimeOnly(22, 0), new TimeOnly(6, 0), true);

    private static ScheduleGenerator.GenerationPolicy Policy(
        int maxShiftsPerDay = 1, decimal maxHoursPerWeek = 48, int maxConsecutive = 6, int minRest = 12) =>
        new(maxShiftsPerDay, maxHoursPerWeek, maxConsecutive, minRest);

    private static ScheduleGenerator.Input Input(
        IEnumerable<ScheduleGenerator.SlotRequirement> reqs,
        IEnumerable<ScheduleGenerator.EligibleStaff> staff,
        IReadOnlyDictionary<int, ScheduleGenerator.ShiftInfo> shifts,
        ScheduleGenerator.GenerationPolicy policy) =>
        new(Mon, reqs.ToList(), staff.ToList(), shifts, policy);

    [Fact]
    public void FillsRoleMatchedSlots_AndLeavesShortfallEmpty()
    {
        const int shiftId = 1, cashierRole = 10;
        var input = Input(
            new[] { new ScheduleGenerator.SlotRequirement(1, shiftId, cashierRole, 2) },
            new[] { new ScheduleGenerator.EligibleStaff(100, cashierRole) },
            new Dictionary<int, ScheduleGenerator.ShiftInfo> { [shiftId] = Morning },
            Policy());

        var slots = ScheduleGenerator.Generate(input);

        slots.Should().HaveCount(2);
        slots.Count(s => s.StaffAccountId == 100).Should().Be(1);
        slots.Count(s => s.StaffAccountId is null).Should().Be(1); // understaffed
    }

    [Fact]
    public void DoesNotAssignSameStaffToTwoShiftsSameDay_WhenMaxShiftsPerDayIs1()
    {
        const int morningId = 1, nightId = 2, role = 10;
        var input = Input(
            new[]
            {
                new ScheduleGenerator.SlotRequirement(1, morningId, role, 1),
                new ScheduleGenerator.SlotRequirement(1, nightId, role, 1)
            },
            new[] { new ScheduleGenerator.EligibleStaff(100, role) },
            new Dictionary<int, ScheduleGenerator.ShiftInfo> { [morningId] = Morning, [nightId] = Night },
            Policy(maxShiftsPerDay: 1));

        var slots = ScheduleGenerator.Generate(input);

        slots.Count(s => s.StaffAccountId == 100).Should().Be(1); // only one of the two same-day slots
    }

    [Fact]
    public void RespectsMinRest_NightThenNextMorningBlocked()
    {
        // Mon night 22:00–06:00(Tue) then Tue morning 06:00 → 0h rest < 12h → blocked.
        const int morningId = 1, nightId = 2, role = 10;
        var input = Input(
            new[]
            {
                new ScheduleGenerator.SlotRequirement(1, nightId, role, 1),   // Mon night
                new ScheduleGenerator.SlotRequirement(2, morningId, role, 1)  // Tue morning
            },
            new[] { new ScheduleGenerator.EligibleStaff(100, role) },
            new Dictionary<int, ScheduleGenerator.ShiftInfo> { [morningId] = Morning, [nightId] = Night },
            Policy(maxShiftsPerDay: 1, minRest: 12));

        var slots = ScheduleGenerator.Generate(input);

        slots.Count(s => s.StaffAccountId == 100).Should().Be(1); // can't take both
    }

    [Fact]
    public void RespectsMaxHoursPerWeek()
    {
        // 8h morning slots, cap 20h → at most 2 slots for one person across the week.
        const int shiftId = 1, role = 10;
        var reqs = Enumerable.Range(1, 5).Select(d => new ScheduleGenerator.SlotRequirement((byte)d, shiftId, role, 1));
        var input = Input(reqs,
            new[] { new ScheduleGenerator.EligibleStaff(100, role) },
            new Dictionary<int, ScheduleGenerator.ShiftInfo> { [shiftId] = Morning },
            Policy(maxShiftsPerDay: 1, maxHoursPerWeek: 20));

        var slots = ScheduleGenerator.Generate(input);

        slots.Count(s => s.StaffAccountId == 100).Should().Be(2); // 2×8h ≤ 20 < 3×8h
    }

    [Fact]
    public void RespectsMaxConsecutiveWorkDays()
    {
        // 7 morning slots Mon–Sun, one staff, cap 3 consecutive days. C3 caps the *run*, not the weekly
        // total: Mon–Wed (run 3) → Thu blocked (would be run 4) → the rest day breaks the run so Fri–Sun
        // is a fresh run of 3. Expect 6 filled, Thu the only empty slot, and no run longer than 3.
        const int shiftId = 1, role = 10;
        var reqs = Enumerable.Range(1, 7).Select(d => new ScheduleGenerator.SlotRequirement((byte)d, shiftId, role, 1));
        var input = Input(reqs,
            new[] { new ScheduleGenerator.EligibleStaff(100, role) },
            new Dictionary<int, ScheduleGenerator.ShiftInfo> { [shiftId] = Morning },
            Policy(maxShiftsPerDay: 1, maxHoursPerWeek: 999, maxConsecutive: 3));

        var slots = ScheduleGenerator.Generate(input);

        slots.Count(s => s.StaffAccountId == 100).Should().Be(6);
        slots.Single(s => s.StaffAccountId is null).WorkDate.Should().Be(Mon.AddDays(3)); // Thursday
        LongestRun(slots.Where(s => s.StaffAccountId == 100).Select(s => s.WorkDate)).Should().Be(3);
    }

    /// <summary>Longest streak of consecutive dates in the set.</summary>
    private static int LongestRun(IEnumerable<DateOnly> dates)
    {
        var sorted = dates.Distinct().OrderBy(d => d).ToList();
        int best = 0, run = 0;
        for (int i = 0; i < sorted.Count; i++)
        {
            run = i > 0 && sorted[i] == sorted[i - 1].AddDays(1) ? run + 1 : 1;
            best = Math.Max(best, run);
        }
        return best;
    }

    [Fact]
    public void BalancesLoad_PrefersLeastLoadedStaff()
    {
        const int shiftId = 1, role = 10;
        var input = Input(
            new[]
            {
                new ScheduleGenerator.SlotRequirement(1, shiftId, role, 1),
                new ScheduleGenerator.SlotRequirement(2, shiftId, role, 1)
            },
            new[]
            {
                new ScheduleGenerator.EligibleStaff(100, role),
                new ScheduleGenerator.EligibleStaff(200, role)
            },
            new Dictionary<int, ScheduleGenerator.ShiftInfo> { [shiftId] = Morning },
            Policy(maxShiftsPerDay: 1, maxHoursPerWeek: 999));

        var slots = ScheduleGenerator.Generate(input);

        slots.Select(s => s.StaffAccountId).Distinct().Should().BeEquivalentTo(new int?[] { 100, 200 });
    }
}
