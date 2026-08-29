using Rpom.Domain.Common;

namespace Rpom.Domain.Sales;

/// <summary>
///     e-Invoice (Hoá đơn điện tử) request. 1:1 specialization of Ticket —
///     PK = FK = TicketId. Existence of row marks Ticket as having a VAT invoice
///     request. v1: data captured only; VNPT/MISA/Viettel integration out of scope.
/// </summary>
public class EInvoice : Entity
{
    /// <summary>PK = FK to Ticket.Id. 1:1 specialization.</summary>
    public long TicketId { get; set; }

    /// <summary>
    ///     Idempotency key sent to MInvoice as <c>key_api</c>. MInvoice dedups on this value across
    ///     the WHOLE tenant, and every RPOM environment (each dev machine, demo, production) shares
    ///     one tenant while numbering tickets from 1 — so anything derived from <see cref="TicketId"/>
    ///     collides between databases and makes MInvoice hand back a stranger's earlier invoice
    ///     instead of issuing a new one. A GUID removes the shared namespace entirely.
    ///
    ///     <para>
    ///     Generated once here and PERSISTED, never recomputed: a retry or a stuck-PUBLISHING
    ///     recovery must resend the SAME key so MInvoice still dedups it, while a genuinely new
    ///     request always carries a key no one has used.
    ///     </para>
    /// </summary>
    public string KeyApi { get; set; } = Guid.NewGuid().ToString("N");

    public string CustomerName { get; set; } = null!;

    /// <summary>Mã số thuế của khách (10 hoặc 13 ký tự).</summary>
    public string? TaxCode { get; set; }

    public string? Address { get; set; }
    public string? Email { get; set; }

    /// <summary>When invoice generated/printed. NULL while pending.</summary>
    public DateTime? IssuedAt { get; set; }

    /// <summary>Assigned by VNPT/MISA/Viettel integration (future). NULL in v1.</summary>
    public string? ExternalInvoiceNumber { get; set; }

    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public string Status { get; set; } = EInvoiceStatus.Pending;
    public string BuyerType { get; set; } = EInvoiceBuyerType.Individual;

    public string? PhoneNumber { get; set; }   // buyerTel (máy tính tiền)
    public string? Cccd { get; set; }           // buyerIdentityCard (máy tính tiền)

    /// <summary>= ClosedAt + publish_delay_minutes. Worker publishes when now >= this.</summary>
    public DateTime? ScheduledPublishAt { get; set; }

    public string? Mcqt { get; set; }           // mã cơ quan thuế (23 chars)
    public string? LookupCode { get; set; }     // sobaomat / mã tra cứu
    public string? InvoiceGuid { get; set; }    // hoadon68_id
    public string? InvoiceSeries { get; set; }  // ký hiệu snapshot
    public int? InvoiceNumber { get; set; }     // shdon

    public int RetryCount { get; set; }
    public string? LastError { get; set; }
    public DateTime? PublishedAt { get; set; }

    /// <summary>Optimistic concurrency (worker vs manual button). EF IsConcurrencyToken.</summary>
    public int Version { get; set; }

    public virtual Ticket Ticket { get; set; } = null!;
}
