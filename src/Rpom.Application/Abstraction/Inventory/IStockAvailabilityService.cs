namespace Rpom.Application.Abstraction.Inventory;

/// <summary>A stockable item that would drop below its low-stock threshold: remaining vs. threshold (base UoM).</summary>
public readonly record struct StockShortage(int ItemId, string ItemName, decimal Available, decimal Threshold);

/// <summary>A cart line blocked because one or more of the stockable items it needs is below threshold.</summary>
public sealed record CartShortage(long CartItemId, int ItemId, string ItemName, IReadOnlyList<StockShortage> Shortages);

/// <summary>
///     Read-only pre-send low-stock gate. Target stockable items = every BOM material of the cart's recipe
///     dishes + every directly-stockable cart item (incl. set-menu components). For each target,
///     available = <c>ItemStock.CurrentQty − Σ demand of ALL PENDING order lines/components − demand of the
///     cart lines being sent</c> (shared pool, all kitchen stations). A cart line is blocked when any of its
///     targets has <c>available &lt; Item.LowStockThreshold</c> (null threshold treated as 0) — i.e. sending
///     this batch would drop stock under the safety floor. Reads only; the caller decides how to reject.
/// </summary>
public interface IStockAvailabilityService
{
    /// <summary>
    ///     Returns the cart lines (from <paramref name="cartItemIds"/>) blocked by the low-stock gate, each
    ///     with the stockable items that are below threshold. Empty list = every line may be sent.
    ///     Negative-quantity (refund) lines are ignored.
    /// </summary>
    Task<IReadOnlyList<CartShortage>> CheckCartAsync(IReadOnlyList<long> cartItemIds, CancellationToken ct);
}
