using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Lookups.GetShiftReservationSlots;

/// <summary>
///     Sinh danh sách mốc giờ đặt bàn từ Begin/End của 1 ca, bước nhảy = config
///     <c>reservation.time_slot_gap_minutes</c>. Mốc chạy từ BeginTime, mỗi bước + gap, và CHỈ giữ mốc
///     &lt; EndTime → mốc cuối cùng luôn thoả <c>mốc + gap &gt;= EndTime</c> (chia chẵn thì mốc cuối + gap =
///     EndTime). Ca qua đêm (IsNextDay / End ≤ Begin) tính theo tổng thời lượng và cuộn vòng 24h. Slots "HH:mm".
/// </summary>
public static class GetShiftReservationSlots
{
    public sealed record Query(int ShiftId) : IQuery<Response>;

    public sealed record Response(
        int ShiftId, TimeOnly BeginTime, TimeOnly EndTime, bool IsNextDay,
        int GapMinutes, IReadOnlyList<string> Slots);   // "HH:mm"

    internal sealed class Handler(IDbContext db, IConfigValueService config) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var shift = await db.Shifts
                .Where(s => s.Id == request.ShiftId)
                .Select(s => new { s.BeginTime, s.EndTime, s.IsNextDay })
                .FirstOrDefaultAsync(ct);
            if (shift is null)
            {
                return Result.Failure<Response>(ShiftErrors.NotFound);
            }

            int gapMinutes = await config.GetIntAsync(ConfigCodes.ReservationTimeSlotGapMinutes, 30, ct);
            if (gapMinutes <= 0)
            {
                return Result.Failure<Response>(Error.BadRequest(
                    "Reservation.TimeSlotGapInvalid",
                    "Cấu hình reservation.time_slot_gap_minutes phải > 0."));
            }

            TimeSpan begin = shift.BeginTime.ToTimeSpan();
            TimeSpan end = shift.EndTime.ToTimeSpan();
            var day = TimeSpan.FromHours(24);
            // Ca qua đêm (hoặc End ≤ Begin) → cộng 1 ngày vào tổng thời lượng.
            TimeSpan total = shift.IsNextDay || end <= begin ? day - begin + end : end - begin;

            var gap = TimeSpan.FromMinutes(gapMinutes);
            var slots = new List<string>();
            for (TimeSpan offset = TimeSpan.Zero; offset < total; offset += gap)
            {
                TimeSpan at = begin + offset;
                if (at >= day) at -= day; // cuộn vòng nếu qua nửa đêm
                slots.Add(TimeOnly.FromTimeSpan(at).ToString("HH:mm"));
            }

            return Result.Success(new Response(
                request.ShiftId, shift.BeginTime, shift.EndTime, shift.IsNextDay, gapMinutes, slots));
        }
    }
}
