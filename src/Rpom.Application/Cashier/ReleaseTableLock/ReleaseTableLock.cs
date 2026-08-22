using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;

namespace Rpom.Application.Cashier.ReleaseTableLock;

/// <summary>
///     Release my operation lock on a table (when leaving the table screen). No-op if the
///     lock is absent or held by someone else. Bumps FLOOR_PLAN when a row was removed so
///     other terminals re-enable the table.
/// </summary>
public static class ReleaseTableLock
{
    public sealed record Command(int TableId) : ICommand;

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IVersionService versionService,
        ITicketTableModeService modeService) : ICommandHandler<Command>
    {
        public async Task<Result> Handle(Command request, CancellationToken ct)
        {
            int staffId = currentStaff.StaffAccountId;
            int canonicalTableId = request.TableId;
            if (await modeService.GetModeAsync(ct) == TicketTableMode.Restaurant)
            {
                canonicalTableId = await db.TicketTableAssignments
                    .AsNoTracking()
                    .Where(row => row.TableId == request.TableId
                                  && row.Ticket.Status == Rpom.Domain.Sales.TicketStatus.Open)
                    .Select(row => row.Ticket.TableId)
                    .FirstOrDefaultAsync(ct);
                if (canonicalTableId == 0)
                {
                    canonicalTableId = request.TableId;
                }
            }
            TableLock? lockRow = await db.TableLocks
                .FirstOrDefaultAsync(l => l.TableId == canonicalTableId && l.StaffAccountId == staffId, ct);

            if (lockRow is null)
            {
                return Result.Success(); // nothing of mine to release
            }

            db.TableLocks.Remove(lockRow);
            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan,
                $"TableLock.Release(tableId={canonicalTableId})", ct);

            return Result.Success();
        }
    }
}
