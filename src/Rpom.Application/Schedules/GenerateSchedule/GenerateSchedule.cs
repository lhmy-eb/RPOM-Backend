using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Scheduling;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Scheduling;
using Rpom.Application.Common;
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
        IScheduleDraftService draftService) : ICommandHandler<Command, Response>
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

            var template = await dbContext.ScheduleTemplates
                .Include(t => t.Lines)
                .FirstOrDefaultAsync(t => t.Id == request.TemplateId && t.IsActive, ct);
            if (template is null)
            {
                return Result.Failure<Response>(ScheduleErrors.TemplateNotFound);
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            IReadOnlyList<ScheduleAssignment>? assignments =
                await draftService.BuildAssignmentsAsync(template.Id, week, now, ct);
            if (assignments is null)
            {
                return Result.Failure<Response>(ScheduleErrors.TemplateNotFound);
            }

            var schedule = new Schedule
            {
                WeekStartDate = week,
                Status = ScheduleStatus.Draft,
                SourceTemplateId = template.Id,
                GenerationType = ScheduleGenerationType.Manual,
                CreatedAt = now,
                UpdatedAt = now,
                Assignments = assignments.ToList()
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

            int filled = assignments.Count(a => a.StaffAccountId is not null);
            return Result.Success(new Response(schedule.Id, week, schedule.Status, assignments.Count, filled));
        }
    }
}
