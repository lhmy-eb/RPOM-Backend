using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;

namespace Rpom.Application.Reservation.GetReservationSlotsForDate;

/// <summary>
///     Every wall-clock mark bookable on one calendar date, pooled from all active shifts and
///     stepped by <c>reservation.time_slot_gap_minutes</c>.
///     <para>
///         Shifts are the source but never the answer. Asking per shift forced the caller to work
///         out which calendar day a mark landed on, and an overnight shift makes that ambiguous:
///         "01:00" of the Ca Đêm that STARTS on the 16th is the 17th. Resolving marks to real
///         instants here and keeping only those on the requested date removes the question — a
///         guest books a time on a date, not a shift.
///     </para>
/// </summary>
public static class GetReservationSlotsForDate
{
    public sealed record Query(DateOnly Date) : IQuery<Response>;

    public sealed record Response(DateOnly Date, IReadOnlyList<string> Slots);   // "HH:mm"

    internal sealed class Handler(IDbContext db, IConfigValueService config)
        : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            int gapMinutes = await config.GetIntAsync(ConfigCodes.ReservationTimeSlotGapMinutes, 30, ct);
            if (gapMinutes <= 0)
            {
                return Result.Failure<Response>(Error.BadRequest(
                    "Reservation.TimeSlotGapInvalid",
                    "Cấu hình reservation.time_slot_gap_minutes phải > 0."));
            }

            var shifts = await db.Shifts
                .Where(s => s.IsActive)
                .Select(s => new { s.BeginTime, s.EndTime, s.IsNextDay })
                .ToListAsync(ct);

            var gap = TimeSpan.FromMinutes(gapMinutes);
            var day = TimeSpan.FromHours(24);
            // SortedSet: two shifts meeting at 14:00 must not offer 14:00 twice.
            var marks = new SortedSet<TimeOnly>();

            foreach (var shift in shifts)
            {
                TimeSpan begin = shift.BeginTime.ToTimeSpan();
                TimeSpan end = shift.EndTime.ToTimeSpan();
                TimeSpan total = shift.IsNextDay || end <= begin ? day - begin + end : end - begin;
                if (total <= TimeSpan.Zero)
                {
                    continue;
                }

                // A shift that crosses midnight lands part of itself on the requested date while
                // having STARTED the day before, so both runs have to be walked.
                foreach (DateOnly startDate in new[] { request.Date.AddDays(-1), request.Date })
                {
                    DateTime shiftStart = startDate.ToDateTime(shift.BeginTime);
                    for (TimeSpan offset = TimeSpan.Zero; offset < total; offset += gap)
                    {
                        DateTime at = shiftStart + offset;
                        if (DateOnly.FromDateTime(at) == request.Date)
                        {
                            marks.Add(TimeOnly.FromDateTime(at));
                        }
                    }
                }
            }

            return Result.Success(new Response(
                request.Date, marks.Select(m => m.ToString("HH:mm")).ToList()));
        }
    }
}
