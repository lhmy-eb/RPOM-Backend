using NSubstitute;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Tables;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Tables;

namespace Rpom.Application.Tests.Cashier;

internal static class TicketTableTestDoubles
{
    public static ITicketTableModeService QuickServiceMode()
    {
        var service = Substitute.For<ITicketTableModeService>();
        service.GetModeAsync(Arg.Any<CancellationToken>()).Returns(TicketTableMode.QuickService);
        return service;
    }

    public static ITableRowLockService RowLock(IDbContext db) => new PostgresTableRowLockService(db);

    public static IReservationHoldGuard AllowHold()
    {
        var guard = Substitute.For<IReservationHoldGuard>();
        guard.EnsureOwnershipIncreaseAllowedAsync(
                Arg.Any<int>(),
                Arg.Any<long?>(),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        return guard;
    }
}
