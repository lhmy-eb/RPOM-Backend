using Rpom.Domain.Inventory;

namespace Rpom.Application.Abstraction.Inventory;

/// <summary>One stockable item + amount (in the item's base UoM) to restock on a return.</summary>
public readonly record struct ReturnIngredient(int ItemId, decimal BaseQty);

/// <summary>
///     Inventory ledger service. All stock mutations go through this service
///     to guarantee the StockMovement ledger + ItemStock cache stay in sync.
///     Mutations are called inside the caller's ambient transaction.
/// </summary>
public interface IStockMovementService
{
    /// <summary>Create a manual movement (STOCK_IN / ADJUST_IN / ADJUST_OUT) + update ItemStock.</summary>
    Task<StockMovement> CreateManualAsync(int itemId, string movementType, decimal signedQty,
        string? reason, int staffId, DateTime now, CancellationToken ct);

    /// <summary>
    ///     Auto-DEDUCT triggered by OrderItem entering PROCESSING.
    ///     If the item HasRecipe, each active BomLine material is deducted.
    ///     If IsStockable &amp;&amp; !HasRecipe, the item itself is deducted.
    ///     Non-stockable items are silently skipped.
    /// </summary>
    Task DeductAsync(long orderItemId, int staffId, CancellationToken ct);

    /// <summary>
    ///     Auto-DEDUCT for a SET-MENU component (OrderItemDetail) entering PROCESSING. Mirrors
    ///     <see cref="DeductAsync"/> for the component's own item; total qty = parent
    ///     OrderItem.Quantity × component Quantity. ReferenceId = parent OrderItem.Id.
    /// </summary>
    Task DeductComponentAsync(int orderItemDetailId, int staffId, CancellationToken ct);

    /// <summary>
    ///     Full BOM breakdown of what a refund OrderItem (negative-qty line) would restock:
    ///     HasRecipe → each active BOM material × |qty|; IsStockable &amp;&amp; !HasRecipe → the item
    ///     itself × |qty|. Used both as the cap for partial restock and as the line set for full
    ///     restock. Empty when the item is neither stockable nor recipe.
    /// </summary>
    Task<IReadOnlyList<ReturnIngredient>> GetReturnBreakdownAsync(long refundOrderItemId, CancellationToken ct);

    /// <summary>
    ///     Restock a kitchen-processed return line (negative-qty refund OrderItem) with explicit
    ///     ingredient quantities (RETURN_IN). Caller validates each line is within the BOM cap.
    ///     ReferenceType=ORDER_RETURN, ReferenceId=refund OrderItem.Id. Idempotent — a second call
    ///     for the same refund line is a no-op. Empty <paramref name="lines"/> restocks nothing.
    /// </summary>
    Task RestockReturnLinesAsync(
        long refundOrderItemId, IReadOnlyList<ReturnIngredient> lines, int staffId, CancellationToken ct);

    /// <summary>
    ///     Full BOM breakdown of what a SET-MENU refund COMPONENT (refund OrderItemDetail) would
    ///     restock. Amount = |parent refund OrderItem.Quantity| × component.Quantity.
    /// </summary>
    Task<IReadOnlyList<ReturnIngredient>> GetComponentReturnBreakdownAsync(
        int refundOrderItemDetailId, CancellationToken ct);

    /// <summary>
    ///     Restock a SET-MENU refund COMPONENT with explicit ingredient quantities (RETURN_IN).
    ///     ReferenceType=ORDER_RETURN_COMPONENT, ReferenceId=refund OrderItemDetail.Id. Idempotent.
    /// </summary>
    Task RestockReturnComponentLinesAsync(
        int refundOrderItemDetailId, IReadOnlyList<ReturnIngredient> lines, int staffId, CancellationToken ct);
}
