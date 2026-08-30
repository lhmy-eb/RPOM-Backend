using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.Scheduling;
using Rpom.Application.Common;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.AutoPublishSchedule;

/// <summary>
///     System-initiated: force-publish next week's DRAFT once the weekly deadline has passed, so staff
///     always get a schedule even if the Manager forgot. Idempotent — skips when there is no next-week
///     schedule or it is no longer a draft. Raises <see cref="SchedulePublishedDomainEvent" /> (P3 emails).
/// </summary>
public static class AutoPublishSchedule
{
    public sealed record Command : ICommand<Response>;

    public sealed record Response(bool Published, int? ScheduleId, string Reason);

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock,
        IVersionService versionService,
        IConfigValueService config) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            DateTime now = clock.UtcNow;
            DateOnly today = VietnamTime.DateOf(now);
            DateOnly thisMonday = ScheduleWeek.MondayOf(today);
            DateOnly nextMonday = thisMonday.AddDays(7);

            WeeklyMoment deadline = WeeklyMoment.Parse(
                await config.GetStringAsync(ConfigCodes.ScheduleAutoPublishDeadline, "SAT 18:00", ct));
            if (now < deadline.MomentInWeekOf(thisMonday))
            {
                return Result.Success(new Response(false, null, "Before publish deadline"));
            }

            Schedule? schedule = await db.Schedules
                .FirstOrDefaultAsync(s => s.WeekStartDate == nextMonday && s.Status != ScheduleStatus.Deleted, ct);
            if (schedule is null)
            {
                return Result.Success(new Response(false, null, "No schedule for next week"));
            }

            if (schedule.Status != ScheduleStatus.Draft)
            {
                return Result.Success(new Response(false, schedule.Id, "Not a draft"));
            }

            schedule.Status = ScheduleStatus.Published;
            schedule.PublishedAt = now;
            schedule.UpdatedAt = now;
            schedule.Raise(new SchedulePublishedDomainEvent(schedule.Id)); // P3 email handler consumes this

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Schedule, $"Schedule.AutoPublish(id={schedule.Id})", ct);

            return Result.Success(new Response(true, schedule.Id, "Published"));
        }
    }
}
