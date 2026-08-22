using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Configuration;
using Rpom.Application.Reservation;
using Rpom.Domain.Common;
using Rpom.Domain.Reservation;

namespace Rpom.Infrastructure.Tables;

internal sealed class ReservationHoldGuard(
    IDbContext db,
    IDateTimeProvider clock,
    IConfigValueService config) : IReservationHoldGuard
{
    public async Task<Result> EnsureOwnershipIncreaseAllowedAsync(
        int tableId,
        long? consumingReservationId,
        CancellationToken ct)
    {
        List<DateTime> targetTimes = await db.ReservationTables
            .AsNoTracking()
            .Where(row => row.TableId == tableId
                          && row.Reservation.Status == ReservationStatus.Booked
                          && (!consumingReservationId.HasValue
                              || row.ReservationId != consumingReservationId.Value))
            .Select(row => row.Reservation.TargetTime)
            .ToListAsync(ct);

        int preBuffer = await config.GetIntAsync(
            ConfigCodes.ReservationPreBufferMinutes,
            30,
            ct);
        int grace = await config.GetIntAsync(
            ConfigCodes.ReservationGracePeriodMinutes,
            30,
            ct);
        DateTime now = clock.UtcNow;

        return targetTimes.Any(target => ReservationWindow.IsHeld(target, preBuffer, grace, now))
            ? Result.Failure(ReservationErrors.TableHeld)
            : Result.Success();
    }
}
