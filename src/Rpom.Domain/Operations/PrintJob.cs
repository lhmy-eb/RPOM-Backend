using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;

namespace Rpom.Domain.Operations;

/// <summary>
///     A queued print request. Created by API triggers (SendOrder, CloseTicket) or
///     by the cashier (tạm tính / kết thúc). Polled by the Windows Print Service,
///     which resolves data + template, prints to PrinterName via the spooler, and
///     reports back PRINTED | FAILED. Reprint = a brand new PrintJob (no retry).
/// </summary>
public class PrintJob : Entity
{
    public long Id { get; set; }

    /// <summary>TAM_TINH | KET_THUC | BEP (see <see cref="PrintType" />).</summary>
    public string PrintType { get; set; } = null!;

    /// <summary>TICKET | ORDER_ITEM | ORDER_ITEM_DETAIL (see <see cref="PrintEntityType" />).</summary>
    public string EntityType { get; set; } = null!;

    /// <summary>The id of the entity to render (Ticket.Id, OrderItem.Id, or OrderItemDetail.Id).</summary>
    public long EntityId { get; set; }

    /// <summary>Windows printer name resolved from PrintConfig at enqueue time.</summary>
    public string PrinterName { get; set; } = null!;

    /// <summary>Cashier scope (XOR with KitchenStationId). Set for TAM_TINH/KET_THUC.</summary>
    public int? CounterId { get; set; }

    /// <summary>Kitchen scope (XOR with CounterId). Set for BEP.</summary>
    public int? KitchenStationId { get; set; }

    /// <summary>PENDING | PRINTED | FAILED (see <see cref="PrintJobStatus" />).</summary>
    public string Status { get; set; } = PrintJobStatus.Pending;

    /// <summary>Failure detail reported by the Print Service. NULL until FAILED.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Poll cursor — Print Service orders pending jobs by CreatedAt.</summary>
    public DateTime CreatedAt { get; set; }

    public DateTime? PrintedAt { get; set; }

    public virtual Counter? Counter { get; set; }
    public virtual KitchenStation? KitchenStation { get; set; }
}
