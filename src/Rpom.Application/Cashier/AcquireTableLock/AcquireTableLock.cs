using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;

namespace Rpom.Application.Cashier.AcquireTableLock;

/// <summary>
///     Acquire-or-heartbeat the operation lock on a table. Idempotent for the holder:
///     a free / mine / stale lock is (re)claimed and its heartbeat refreshed; a live lock
///     held by another staff is rejected. A genuine (re)acquisition bumps FLOOR_PLAN so other
///     terminals disable the table; a pure heartbeat does not.
/// </summary>
public static class AcquireTableLock
{
    public sealed record Command(int TableId) : ICommand<Response>;

    public sealed record Response(
        int TableId,
        int StaffAccountId,
        string StaffName,
        DateTime AcquiredAt,
        DateTime ExpiresAt,
        int TtlSeconds);

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService,
        IConfigValueService config,
        ITicketTableModeService modeService,
        ITableOperationGuard operationGuard) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var table = await db.Tables
                .Where(t => t.Id == request.TableId && t.IsActive)
                .Select(t => new { t.Id })
                .FirstOrDefaultAsync(ct);
            if (table is null)
            {
                return Result.Failure<Response>(TableErrors.NotFound);
            }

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

            DateTime now = clock.UtcNow;
            int ttl = await config.GetIntAsync(
                ConfigCodes.TableLockTtlSeconds, ITableOperationGuard.DefaultTtlSeconds, ct);
            DateTime cutoff = now.AddSeconds(-ttl);
            int staffId = currentStaff.StaffAccountId;

            TableLock? previousLock = await db.TableLocks.AsNoTracking().FirstOrDefaultAsync(
                l => l.TableId == canonicalTableId, ct);
            Result held = await operationGuard.EnsureHeldAsync(canonicalTableId, staffId, ct);
            if (held.IsFailure)
            {
                return Result.Failure<Response>(held.Error);
            }

            TableLock lockRow = await db.TableLocks.AsNoTracking()
                .SingleAsync(row => row.TableId == canonicalTableId, ct);
            bool newAcquisition = previousLock is null
                                  || (previousLock.StaffAccountId != staffId
                                      && previousLock.LastHeartbeatAt < cutoff);
            if (newAcquisition)
            {
                await versionService.BumpAsync(VersionScopes.FloorPlan,
                    $"TableLock.Acquire(tableId={canonicalTableId})", ct);
            }

            return Result.Success(new Response(
                lockRow.TableId, lockRow.StaffAccountId, lockRow.StaffName,
                lockRow.AcquiredAt, lockRow.LastHeartbeatAt.AddSeconds(ttl), ttl));
        }
    }
}
