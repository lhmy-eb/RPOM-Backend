using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Restaurant;

namespace Rpom.Application.Cashier;

public static class TicketTableStatusSynchronizer
{
    public static async Task RefreshAsync(
        IDbContext db,
        IEnumerable<int> tableIds,
        DateTime now,
        CancellationToken ct)
    {
        int[] ids = tableIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        HashSet<int> occupiedIds = (await db.TicketTableAssignments
                .AsNoTracking()
                .Where(assignment => ids.Contains(assignment.TableId))
                .Select(assignment => assignment.TableId)
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();

        // Phiếu tách không có dòng assignment nhưng khách vẫn ngồi ở bàn — bàn chỉ trống khi
        // MỌI phiếu trên nó đã đóng hoặc huỷ.
        occupiedIds.UnionWith(await SplitTicketRules.SplitOccupiedTableIdsAsync(db, ids, ct));

        List<Table> tables = await db.Tables
            .Where(table => ids.Contains(table.Id))
            .ToListAsync(ct);

        foreach (Table table in tables)
        {
            table.Status = occupiedIds.Contains(table.Id)
                ? TableStatus.Occupied
                : TableStatus.Available;
            table.UpdatedAt = now;
        }

        await db.SaveChangesAsync(ct);
    }
}
