using Rpom.Domain.Common;

namespace Rpom.Domain.Documents;

/// <summary>
///     Generic voucher header. v1 backs Receive/Payment cash vouchers; kept generic so future
///     document types (e.g. inventory in/out) can reuse it. Sales documents are NOT stored here —
///     they remain their own aggregate (Ticket / TicketInvoice).
/// </summary>
public class Document : Entity
{
    public long Id { get; set; }

    /// <summary>Series per direction + date, e.g. PC-20260712-003. Unique.</summary>
    public string Code { get; set; } = null!;

    public int DocumentTypeId { get; set; }

    /// <summary>RECEIVE | PAYMENT — denormalized from DocumentType for list/report/code series.</summary>
    public string Direction { get; set; } = null!;

    public DateOnly DocumentDate { get; set; }
    public string? Description { get; set; }

    /// <summary>ACTIVE | VOIDED (see <see cref="DocumentStatus" />).</summary>
    public string Status { get; set; } = DocumentStatus.Active;

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public virtual DocumentType DocumentType { get; set; } = null!;
    public virtual Receive? Receive { get; set; }
    public virtual Payment? Payment { get; set; }
}
