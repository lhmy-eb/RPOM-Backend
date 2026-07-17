using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;

namespace Rpom.Domain.Operations;

/// <summary>
///     Maps a (scope, PrintType) to the Windows printer the cashier/kitchen picked
///     once in config. Enqueue resolves PrinterName from here. Scope is Counter
///     (cashier: TAM_TINH/KET_THUC) XOR KitchenStation (kitchen: BEP).
/// </summary>
public class PrintConfig : Entity
{
    public int Id { get; set; }

    /// <summary>Cashier scope (XOR with KitchenStationId).</summary>
    public int? CounterId { get; set; }

    /// <summary>Kitchen scope (XOR with CounterId).</summary>
    public int? KitchenStationId { get; set; }

    /// <summary>TAM_TINH | KET_THUC | BEP (see <see cref="PrintType" />).</summary>
    public string PrintType { get; set; } = null!;

    /// <summary>Windows printer name selected by staff.</summary>
    public string PrinterName { get; set; } = null!;

    public DateTime UpdatedAt { get; set; }

    public virtual Counter? Counter { get; set; }
    public virtual KitchenStation? KitchenStation { get; set; }
}
