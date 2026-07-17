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

namespace Rpom.Application.Schedules.ScrapSchedule;

/// <summary>
///     DRAFT → DELETED (soft). A published schedule can never be scrapped. Scrapping frees the week
///     (the live-week unique index ignores DELETED) so it can be regenerated.
/// </summary>
public static class ScrapSchedule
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

            s.Status = ScheduleStatus.Deleted;
            s.UpdatedAt = now;

            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Schedule),
                EntityId = s.Id,
                Action = "SCRAP",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Schedule scrapped for week {s.WeekStartDate:yyyy-MM-dd}"
            });
            await dbContext.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Schedule, $"Schedule.Scrap(id={s.Id})", ct);

            return Result.Success();
        }
    }
}
