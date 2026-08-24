using Rpom.Domain.Common;

namespace Rpom.Domain.Sales;

/// <summary>
///     Immutable table snapshot captured with a ticket invoice. Table identity and code
///     deliberately do not reference the mutable restaurant table entity.
/// </summary>
public sealed class TicketInvoiceTable : Entity
{
    public long TicketInvoiceId { get; set; }
    public int TableId { get; set; }
    public string TableCode { get; set; } = null!;
    public bool IsPrimary { get; set; }

    public TicketInvoice TicketInvoice { get; set; } = null!;
}
