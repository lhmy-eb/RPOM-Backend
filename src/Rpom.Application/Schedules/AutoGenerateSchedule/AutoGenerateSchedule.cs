using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Scheduling;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.Scheduling;
using Rpom.Application.Common;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.AutoGenerateSchedule;

/// <summary>
///     System-initiated: create next week's DRAFT from the configured auto template once the weekly
///     run-at moment has passed. Idempotent — skips when the week already has a live schedule, so the
///     15-minute job cadence can re-fire safely. No AuditLog (no staff actor; mirrors MarkLateOrderItems).
/// </summary>
public static class AutoGenerateSchedule
{
    public sealed record Command : ICommand<Response>;

    public sealed record Response(bool Generated, int? ScheduleId, string Reason);

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock,
        IVersionService versionService,
        IScheduleDraftService draftService,
        IConfigValueService config) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            string? autoIdRaw = await config.GetAsync(ConfigCodes.ScheduleAutoGenerateTemplateId, ct);
            if (!int.TryParse(autoIdRaw, out int templateId) || templateId <= 0)
            {
                return Result.Success(new Response(false, null, "No auto template configured"));
            }

            DateTime now = clock.UtcNow;
            DateOnly today = VietnamTime.DateOf(now);
            DateOnly thisMonday = ScheduleWeek.MondayOf(today);
            DateOnly nextMonday = thisMonday.AddDays(7);

            WeeklyMoment runAt = WeeklyMoment.Parse(
                await config.GetStringAsync(ConfigCodes.ScheduleAutoGenerateRunAt, "MON 00:00", ct));
            if (now < runAt.MomentInWeekOf(thisMonday))
            {
                return Result.Success(new Response(false, null, "Before run-at moment"));
            }

            bool exists = await db.Schedules
                .AnyAsync(s => s.WeekStartDate == nextMonday && s.Status != ScheduleStatus.Deleted, ct);
            if (exists)
            {
                return Result.Success(new Response(false, null, "Next week already has a schedule"));
            }

            IReadOnlyList<ScheduleAssignment>? assignments =
                await draftService.BuildAssignmentsAsync(templateId, nextMonday, now, ct);
            if (assignments is null)
            {
                return Result.Success(new Response(false, null, "Auto template missing/inactive"));
            }

            var schedule = new Schedule
            {
                WeekStartDate = nextMonday,
                Status = ScheduleStatus.Draft,
                SourceTemplateId = templateId,
                GenerationType = ScheduleGenerationType.Auto,
                CreatedAt = now,
                UpdatedAt = now,
                Assignments = assignments.ToList()
            };
            db.Schedules.Add(schedule);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Race with a concurrent manual create — the live-week unique index caught it. Treat as skip.
                return Result.Success(new Response(false, null, "Concurrent create — skipped"));
            }

            await versionService.BumpAsync(VersionScopes.Schedule, $"Schedule.AutoGenerate(id={schedule.Id})", ct);
            return Result.Success(new Response(true, schedule.Id, "Generated"));
        }
    }
}
