using Rpom.Domain.Common;

namespace Rpom.Application.Abstraction.Tables;

public interface IReservationHoldGuard
{
    Task<Result> EnsureOwnershipIncreaseAllowedAsync(
        int tableId,
        long? consumingReservationId,
        CancellationToken ct);
}
