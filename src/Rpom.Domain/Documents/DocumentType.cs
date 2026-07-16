using Rpom.Domain.Common;

namespace Rpom.Domain.Documents;

/// <summary>
///     Catalog of cash voucher reasons (e.g. "Trả nhà cung cấp"). Owner-managed master data.
///     <see cref="Direction" /> fixes whether a type is used for Receive (thu) or Payment (chi).
/// </summary>
public class DocumentType : Entity
{
    public int Id { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;

    /// <summary>RECEIVE | PAYMENT (see <see cref="DocumentDirection" />).</summary>
    public string Direction { get; set; } = null!;

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
