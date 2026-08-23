using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Tables;

namespace Rpom.Infrastructure.Tables;

internal sealed class PostgresTableRowLockService(IDbContext db) : ITableRowLockService
{
    public async Task LockAsync(IEnumerable<int> tableIds, CancellationToken ct)
    {
        int[] ids = tableIds.Distinct().Order().ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        await db.Tables
            .FromSqlInterpolated(
                $"SELECT * FROM public.tables WHERE id = ANY({ids}) ORDER BY id FOR UPDATE")
            .LoadAsync(ct);
    }
}
