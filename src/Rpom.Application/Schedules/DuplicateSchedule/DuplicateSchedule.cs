using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Scheduling;
using Rpom.Application.Common;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.DuplicateSchedule;

/// <summary>
///     Manager creates a new week's DRAFT by copying an existing schedule's assignments (staff kept),
///     shifting each slot to the same weekday of the target week. Same week rules as manual generate
///     (Monday ≥ N+1, one live schedule per week). Independent of the source after creation.
/// </summary>
public static class DuplicateSchedule
{
    public sealed record Command(int SourceScheduleId, DateOnly WeekStartDate) : ICommand<Response>;

    public sealed record Response(int Id, DateOnly WeekStartDate, string Status, int AssignmentCount, int FilledCount);

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            DateOnly week = request.WeekStartDate;
            if (!ScheduleWeek.IsMonday(week))
            {
                return Result.Failure<Response>(ScheduleErrors.WeekNotMonday);
            }

            DateOnly today = VietnamTime.DateOf(clock.UtcNow);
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

            Schedule? source = await dbContext.Schedules
                .Include(s => s.Assignments)
                .FirstOrDefaultAsync(s => s.Id == request.SourceScheduleId && s.Status != ScheduleStatus.Deleted, ct);
            if (source is null)
            {
                return Result.Failure<Response>(ScheduleErrors.NotFound);
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            // Copy each slot to the SAME weekday of the target week (offset from the source Monday).
            var assignments = source.Assignments
                .Select(a => new ScheduleAssignment
                {
                    WorkDate = week.AddDays(a.WorkDate.DayNumber - source.WeekStartDate.DayNumber),
                    ShiftId = a.ShiftId,
                    RoleId = a.RoleId,
                    StaffAccountId = a.StaffAccountId,
                    CreatedAt = now,
                    UpdatedAt = now
                })
                .ToList();

            var schedule = new Schedule
            {
                WeekStartDate = week,
                Status = ScheduleStatus.Draft,
                SourceTemplateId = source.SourceTemplateId, // carry lineage; independent after creation
                GenerationType = ScheduleGenerationType.Manual,
                CreatedAt = now,
                UpdatedAt = now,
                Assignments = assignments
            };
            dbContext.Schedules.Add(schedule);

            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            await dbContext.SaveChangesAsync(ct);

            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Schedule),
                EntityId = schedule.Id,
                Action = "DUPLICATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Schedule duplicated for week {week:yyyy-MM-dd} from schedule #{source.Id} "
                          + $"(week {source.WeekStartDate:yyyy-MM-dd})"
            });
            await dbContext.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Schedule, $"Schedule.Duplicate(id={schedule.Id})", ct);

            int filled = assignments.Count(a => a.StaffAccountId is not null);
            return Result.Success(new Response(schedule.Id, week, schedule.Status, assignments.Count, filled));
        }
    }
}
