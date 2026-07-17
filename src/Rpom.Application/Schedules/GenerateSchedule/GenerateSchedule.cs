using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.Scheduling;
using Rpom.Application.Scheduling.Generation;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.GenerateSchedule;

/// <summary>
///     Manager generates a week's draft schedule from a template using the greedy generator (§4).
///     Manual generation is allowed for week ≥ N+1 only; one live schedule per week.
/// </summary>
public static class GenerateSchedule
{
    public sealed record Command(int TemplateId, DateOnly WeekStartDate) : ICommand<Response>;

    public sealed record Response(int Id, DateOnly WeekStartDate, string Status, int AssignmentCount, int FilledCount);

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService,
        IConfigValueService config) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            DateOnly week = request.WeekStartDate;
            if (!ScheduleWeek.IsMonday(week))
            {
                return Result.Failure<Response>(ScheduleErrors.WeekNotMonday);
            }

            DateOnly today = DateOnly.FromDateTime(clock.UtcNow);
            if (week < ScheduleWeek.NextMonday(today))
            {
                return Result.Failure<Response>(ScheduleErrors.WeekNotFutureEnough);
            }

            bool weekTaken = await dbContext.Schedules
                .AnyAsync(s => s.WeekStartDate == week && s.Status != ScheduleStatus.Deleted, ct);
            if (weekTaken)
            {
                return Result.Failure<Response>(ScheduleErrors.WeekAlreadyHasSchedule);
            }

            var template = await dbContext.ScheduleTemplates
                .Include(t => t.Lines)
                .FirstOrDefaultAsync(t => t.Id == request.TemplateId && t.IsActive, ct);
            if (template is null)
            {
                return Result.Failure<Response>(ScheduleErrors.TemplateNotFound);
            }

            IReadOnlyList<ScheduleGenerator.GeneratedSlot> slots =
                await BuildAndRunGeneratorAsync(template, week, ct);

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;
            var schedule = new Schedule
            {
                WeekStartDate = week,
                Status = ScheduleStatus.Draft,
                SourceTemplateId = template.Id,
                GenerationType = ScheduleGenerationType.Manual,
                CreatedAt = now,
                UpdatedAt = now,
                Assignments = slots.Select(s => new ScheduleAssignment
                {
                    WorkDate = s.WorkDate,
                    ShiftId = s.ShiftId,
                    RoleId = s.RoleId,
                    StaffAccountId = s.StaffAccountId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList()
            };
            dbContext.Schedules.Add(schedule);

            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            await dbContext.SaveChangesAsync(ct);

            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Schedule),
                EntityId = schedule.Id,
                Action = "GENERATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Schedule generated (manual) for week {week:yyyy-MM-dd} from template {template.Name}"
            });
            await dbContext.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Schedule, $"Schedule.Generate(id={schedule.Id})", ct);

            int filled = slots.Count(s => s.StaffAccountId is not null);
            return Result.Success(new Response(schedule.Id, week, schedule.Status, slots.Count, filled));
        }

        private async Task<IReadOnlyList<ScheduleGenerator.GeneratedSlot>> BuildAndRunGeneratorAsync(
            ScheduleTemplate template, DateOnly week, CancellationToken ct)
        {
            var requirements = template.Lines
                .Select(l => new ScheduleGenerator.SlotRequirement(l.DayOfWeek, l.ShiftId, l.RoleId, l.RequiredCount))
                .ToList();

            var shiftIds = requirements.Select(r => r.ShiftId).Distinct().ToList();
            var shifts = await dbContext.Shifts
                .Where(s => shiftIds.Contains(s.Id))
                .ToDictionaryAsync(
                    s => s.Id,
                    s => new ScheduleGenerator.ShiftInfo(s.BeginTime, s.EndTime, s.IsNextDay),
                    ct);

            var roleIds = requirements.Select(r => r.RoleId).Distinct().ToList();
            var staff = await dbContext.StaffAccounts
                .Where(s => roleIds.Contains(s.RoleId) && s.IsActive && !s.IsLocked)
                .Select(s => new ScheduleGenerator.EligibleStaff(s.Id, s.RoleId))
                .ToListAsync(ct);

            var policy = new ScheduleGenerator.GenerationPolicy(
                await config.GetIntAsync(ConfigCodes.ScheduleMaxShiftsPerDay, 1, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMaxHoursPerWeek, 48, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMaxConsecutiveWorkDays, 6, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMinRestHoursBetweenShifts, 12, ct));

            return ScheduleGenerator.Generate(
                new ScheduleGenerator.Input(week, requirements, staff, shifts, policy));
        }
    }
}
