using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier;

/// <summary>
///     One definition of a "split ticket": an OPEN ticket created by a RESTAURANT split in place.
///     It holds no <see cref="TicketTableAssignment" /> row, so ownership-based queries miss it;
///     these helpers add it back wherever physical presence at a table matters.
/// </summary>
internal static class SplitTicketRules
{
    /// <summary>OPEN split tickets sitting on any of <paramref name="tableIds" />.</summary>
    public static IQueryable<Ticket> ResidentSplitTickets(IDbContext db, IReadOnlyCollection<int> tableIds) =>
        db.Tickets
            .Where(ticket => ticket.Status == TicketStatus.Open
                             && ticket.SplitFromTicketId != null
                             && tableIds.Contains(ticket.TableId));

    /// <summary>True when at least one OPEN split ticket sits on <paramref name="tableId" />.</summary>
    public static Task<bool> AnyResidentSplitTicketAsync(IDbContext db, int tableId, CancellationToken ct) =>
        ResidentSplitTickets(db, new[] { tableId }).AnyAsync(ct);

    /// <summary>Distinct table ids occupied by an OPEN split ticket, among <paramref name="tableIds" />.</summary>
    public static Task<List<int>> SplitOccupiedTableIdsAsync(
        IDbContext db, IReadOnlyCollection<int> tableIds, CancellationToken ct) =>
        ResidentSplitTickets(db, tableIds)
            .AsNoTracking()
            .Select(ticket => ticket.TableId)
            .Distinct()
            .ToListAsync(ct);
}
