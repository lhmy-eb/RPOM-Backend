using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.PublishSchedule;

/// <summary>
///     DRAFT → PUBLISHED. Publishable at any time for any week. Raises
///     <see cref="SchedulePublishedDomainEvent" /> so P3 can email the assigned staff.
/// </summary>
public static class PublishSchedule
{
    public sealed record Command(int Id) : ICommand;

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService) : ICommandHandler<Command>
    {
        public async Task<Result> Handle(Command request, CancellationToken ct)
        {
            Schedule? s = await dbContext.Schedules.FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (s is null)
            {
                return Result.Failure(ScheduleErrors.NotFound);
            }

            if (s.Status != ScheduleStatus.Draft)
            {
                return Result.Failure(ScheduleErrors.NotDraft);
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            s.Status = ScheduleStatus.Published;
            s.PublishedAt = now;
            s.UpdatedAt = now;
            s.Raise(new SchedulePublishedDomainEvent(s.Id)); // P3 email handler consumes this

            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Schedule),
                EntityId = s.Id,
                Action = "PUBLISH",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Schedule published for week {s.WeekStartDate:yyyy-MM-dd}"
            });
            await dbContext.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Schedule, $"Schedule.Publish(id={s.Id})", ct);

            return Result.Success();
        }
    }
}
