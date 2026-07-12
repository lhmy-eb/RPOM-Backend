using Rpom.Domain.Common;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Domain.Documents;

/// <summary>Phiếu chi — cash paid OUT of the drawer (expense / hand-off).</summary>
public class Payment : Entity
{
    /// <summary>Shared PK — equals the owning <see cref="Document" />'s Id.</summary>
    public long DocumentId { get; set; }

    public long CashDrawerSessionId { get; set; }
    public int CounterId { get; set; }
    public decimal Amount { get; set; }
    public string? PayeeName { get; set; }
    public DateTime CreatedAt { get; set; }

    public virtual Document Document { get; set; } = null!;
    public virtual CashDrawerSession CashDrawerSession { get; set; } = null!;
}
