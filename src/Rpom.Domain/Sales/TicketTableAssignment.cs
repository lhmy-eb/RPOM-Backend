using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;

namespace Rpom.Domain.Sales;

/// <summary>
///     Current ownership of a physical table by an open ticket. Every assigned table,
///     including the primary table mirrored by <see cref="Ticket.TableId"/>, has one row.
/// </summary>
public sealed class TicketTableAssignment : Entity
{
    public long TicketId { get; set; }
    public int TableId { get; set; }
    public bool IsPrimary { get; set; }
    public DateTime AssignedAt { get; set; }

    public Ticket Ticket { get; set; } = null!;
    public Table Table { get; set; } = null!;
}
