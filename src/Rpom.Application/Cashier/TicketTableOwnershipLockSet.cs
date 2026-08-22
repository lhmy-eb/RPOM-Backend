using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;

namespace Rpom.Application.Cashier;

internal static class TicketTableOwnershipLockSet
{
    public static async Task<bool> StillMatchesAsync(
        IDbContext db,
        long ticketId,
        int discoveredPrimaryTableId,
        IEnumerable<int> discoveredTableIds,
        CancellationToken ct)
    {
        int? currentPrimaryTableId = await db.Tickets
            .AsNoTracking()
            .Where(ticket => ticket.Id == ticketId)
            .Select(ticket => (int?)ticket.TableId)
            .SingleOrDefaultAsync(ct);
        if (currentPrimaryTableId != discoveredPrimaryTableId)
        {
            return false;
        }

        int[] expected = discoveredTableIds.Distinct().Order().ToArray();
        int[] current = await db.TicketTableAssignments
            .AsNoTracking()
            .Where(assignment => assignment.TicketId == ticketId)
            .Select(assignment => assignment.TableId)
            .OrderBy(tableId => tableId)
            .ToArrayAsync(ct);

        // Keep compatibility with legacy/unit-test tickets that predate normalized ownership.
        if (current.Length == 0 && currentPrimaryTableId.HasValue)
        {
            current = [currentPrimaryTableId.Value];
        }

        return expected.SequenceEqual(current);
    }
}
