using Rpom.Domain.Common;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Domain.Documents;

/// <summary>Phiếu thu — cash paid INTO the drawer that is not sale revenue.</summary>
public class Receive : Entity
{
    /// <summary>Shared PK — equals the owning <see cref="Document" />'s Id.</summary>
    public long DocumentId { get; set; }

    public long CashDrawerSessionId { get; set; }
    public int CounterId { get; set; }
    public decimal Amount { get; set; }
    public string? PayerName { get; set; }
    public DateTime CreatedAt { get; set; }

    public virtual Document Document { get; set; } = null!;
    public virtual CashDrawerSession CashDrawerSession { get; set; } = null!;
}
