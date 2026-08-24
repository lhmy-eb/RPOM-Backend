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

        string staffName = await ResolveStaffNameAsync(staffId, ct);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            // One atomic statement covers both the missing-row and takeover paths.
            // In particular, two contexts cannot both stage an Added entity and then
            // discover the PK collision only at the caller's final SaveChanges.
            int affected = await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO public.table_locks
                    (table_id, staff_account_id, staff_name, acquired_at, last_heartbeat_at)
                VALUES ({tableId}, {staffId}, {staffName}, {now}, {now})
                ON CONFLICT (table_id) DO UPDATE SET
                    staff_account_id = EXCLUDED.staff_account_id,
                    staff_name = EXCLUDED.staff_name,
                    acquired_at = CASE
                        WHEN public.table_locks.staff_account_id = EXCLUDED.staff_account_id
                            THEN public.table_locks.acquired_at
                        ELSE EXCLUDED.acquired_at
                    END,
                    last_heartbeat_at = EXCLUDED.last_heartbeat_at
                WHERE public.table_locks.staff_account_id = EXCLUDED.staff_account_id
                   OR public.table_locks.last_heartbeat_at < {cutoff}", ct);

            if (affected == 1)
            {
                TableLock? local = db.TableLocks.Local.FirstOrDefault(row => row.TableId == tableId);
                if (local is not null)
                {
                    if (local.StaffAccountId != staffId)
                    {
                        local.StaffAccountId = staffId;
                        local.StaffName = staffName;
                        local.AcquiredAt = now;
                    }
                    local.LastHeartbeatAt = now;
                }
                return Result.Success();
            }

            TableLock? holder = await db.TableLocks
                .AsNoTracking()
                .FirstOrDefaultAsync(row => row.TableId == tableId, ct);
            if (holder is not null && holder.LastHeartbeatAt >= cutoff)
            {
                return Result.Failure(TableLockErrors.HeldByOther(holder.StaffName));
            }
            // The holder may have released between the conditional upsert and this
            // read. Retry once so a table that is now free is acquired, not refused.
        }

        return Result.Failure(TableLockErrors.HeldByOther(string.Empty));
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
