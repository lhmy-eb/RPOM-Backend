using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Scheduling;
using Rpom.Application.Configuration;
using Rpom.Application.Scheduling.Generation;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Scheduling;

internal sealed class ScheduleDraftService(IDbContext db, IConfigValueService config) : IScheduleDraftService
{
    public async Task<IReadOnlyList<ScheduleAssignment>?> BuildAssignmentsAsync(
        int templateId, DateOnly weekStartDate, DateTime now, CancellationToken ct)
    {
        ScheduleTemplate? template = await db.ScheduleTemplates
            .Include(t => t.Lines)
            .FirstOrDefaultAsync(t => t.Id == templateId && t.IsActive, ct);
        if (template is null)
        {
            return null;
        }

        var requirements = template.Lines
            .Select(l => new ScheduleGenerator.SlotRequirement(l.DayOfWeek, l.ShiftId, l.RoleId, l.RequiredCount))
            .ToList();

        var shiftIds = requirements.Select(r => r.ShiftId).Distinct().ToList();
        var shifts = await db.Shifts.Where(s => shiftIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => new ScheduleGenerator.ShiftInfo(s.BeginTime, s.EndTime, s.IsNextDay), ct);

        var roleIds = requirements.Select(r => r.RoleId).Distinct().ToList();
        var staff = await db.StaffAccounts
            .Where(s => roleIds.Contains(s.RoleId) && s.IsActive && !s.IsLocked)
            .Select(s => new ScheduleGenerator.EligibleStaff(s.Id, s.RoleId))
            .ToListAsync(ct);

        var policy = new ScheduleGenerator.GenerationPolicy(
            await config.GetIntAsync(ConfigCodes.ScheduleMaxShiftsPerDay, 1, ct),
            await config.GetIntAsync(ConfigCodes.ScheduleMaxHoursPerWeek, 48, ct),
            await config.GetIntAsync(ConfigCodes.ScheduleMaxConsecutiveWorkDays, 6, ct),
            await config.GetIntAsync(ConfigCodes.ScheduleMinRestHoursBetweenShifts, 12, ct));

        IReadOnlyList<ScheduleGenerator.GeneratedSlot> slots = ScheduleGenerator.Generate(
            new ScheduleGenerator.Input(weekStartDate, requirements, staff, shifts, policy));

        return slots.Select(s => new ScheduleAssignment
        {
            WorkDate = s.WorkDate, ShiftId = s.ShiftId, RoleId = s.RoleId,
            StaffAccountId = s.StaffAccountId, CreatedAt = now, UpdatedAt = now
        }).ToList();
    }
}
