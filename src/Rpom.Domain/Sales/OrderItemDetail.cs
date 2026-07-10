using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;

namespace Rpom.Domain.Sales;

/// <summary>
///     Sub-detail of OrderItem for SET_MENU breakdown. Mirrors CartItemDetail but
///     for SENT state (immutable once parent sent). Created from CartItemDetail on
///     Order DRAFT → SENT.
///     <para>
///     Component-level kitchen lifecycle (Option B): a set component that is kitchen-routed
///     (<see cref="KitchenStationId"/> != null) is cooked INDEPENDENTLY at its station —
///     StartCook/MarkReady/MarkDone act on the component; the parent OrderItem's status is DERIVED
///     (READY/DONE when all its kitchen components reach READY/DONE). Components without a station
///     do not appear on the KDS and do not gate the parent.
///     </para>
/// </summary>
public class OrderItemDetail : Entity
{
    public int Id { get; set; }
    public long OrderItemId { get; set; }

    /// <summary>NULL for MAIN_COMPONENT.</summary>
    public int? ChoiceCategoryId { get; set; }

    public int ItemId { get; set; }
    public string ItemName { get; set; } = null!;

    /// <summary>MAIN_COMPONENT | MODIFIER (see <see cref="ComponentType" />).</summary>
    public string ComponentType { get; set; } = null!;

    public decimal Quantity { get; set; } = 1;
    public decimal ExtraPrice { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }

    /// <summary>
    ///     Snapshot of the component item's KitchenStationId at SEND time. NULL = not kitchen-routed
    ///     (no KDS lifecycle). Only components with a station are cooked independently.
    /// </summary>
    public int? KitchenStationId { get; set; }
    public string Status { get; set; } = OrderItemStatus.Pending;
    public DateTime? StartCookAt { get; set; }
    public DateTime? ReadyAt { get; set; }
    public DateTime? DoneAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Stamped true by MarkLateOrderItemsJob when this PENDING kitchen-routed component
    /// exceeds its prep threshold. Sticky — never cleared.</summary>
    public bool IsLate { get; set; }

    /// <summary>Frozen at MarkDoneComponent: round((DoneAt − parent.SentAt) minutes)
    /// − (component Item.PrepMinutes ?? 15). Signed. NULL until DONE.</summary>
    public int? LateMinutes { get; set; }

    public virtual OrderItem OrderItem { get; set; } = null!;
    public virtual ChoiceCategory? ChoiceCategory { get; set; }
    public virtual Item Item { get; set; } = null!;
    public virtual KitchenStation? KitchenStation { get; set; }
}
