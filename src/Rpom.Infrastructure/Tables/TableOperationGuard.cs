using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;

namespace Rpom.Infrastructure.Tables;

internal sealed class TableOperationGuard(IDbContext db, IDateTimeProvider clock, IConfigValueService config)
    : ITableOperationGuard
{
    public async Task<Result> EnsureHeldAsync(int tableId, int staffId, CancellationToken ct)
    {
        DateTime now = clock.UtcNow;
        int ttl = await config.GetIntAsync(
            ConfigCodes.TableLockTtlSeconds, ITableOperationGuard.DefaultTtlSeconds, ct);
        DateTime cutoff = now.AddSeconds(-ttl);

        TableLock? lockRow = await db.TableLocks.FirstOrDefaultAsync(l => l.TableId == tableId, ct);

        // The only thing worth refusing is a table someone else is actively on.
        // A missing or expired row means nobody holds it — the TTL already declared
        // that abandoned — so take it rather than making the caller ask separately.
        // AcquireTableLock has always allowed exactly this takeover; doing it here
        // removes the round trip clients used to pay before every write.
        if (lockRow is not null
            && lockRow.StaffAccountId != staffId
            && lockRow.LastHeartbeatAt >= cutoff)
        {
            return Result.Failure(TableLockErrors.HeldByOther(lockRow.StaffName));
        }

        if (lockRow is null)
        {
            lockRow = new TableLock
            {
                TableId = tableId,
                StaffAccountId = staffId,
                StaffName = await ResolveStaffNameAsync(staffId, ct),
                AcquiredAt = now,
                LastHeartbeatAt = now,
            };
            db.TableLocks.Add(lockRow);
            return Result.Success();
        }

        if (lockRow.StaffAccountId != staffId)
        {
            // Expired and left by someone else — take it over.
            lockRow.StaffAccountId = staffId;
            lockRow.StaffName = await ResolveStaffNameAsync(staffId, ct);
            lockRow.AcquiredAt = now;
        }

        // An active write keeps the lock alive; persisted by the caller's SaveChanges.
        lockRow.LastHeartbeatAt = now;
        return Result.Success();
    }

    /// <summary>
    ///     Only hit when the row is created or taken over — a heartbeat on our own lock
    ///     needs no name. Mirrors AcquireTableLock, which reads the same column for the
    ///     holder name the floor plan renders.
    /// </summary>
    private async Task<string> ResolveStaffNameAsync(int staffId, CancellationToken ct)
        => await db.StaffAccounts
            .Where(s => s.Id == staffId)
            .Select(s => s.FullName)
            .FirstOrDefaultAsync(ct) ?? string.Empty;
}
