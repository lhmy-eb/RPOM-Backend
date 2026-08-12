using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.Kitchen.GetReturnIngredients;

/// <summary>
///     Liệt kê các ingredient (stockable item) cần nhập số lượng khi bếp xử lý trả hàng (process-return) cho
///     một order item, theo khu bếp hiện tại. Dùng để FE dựng form process-return.
///     <list type="bullet">
///         <item><b>Món thường</b> (không phải set menu/combo): phải thuộc station hiện tại. HasRecipe → trả
///         danh sách material (qua BOM); IsStockable → trả chính nó. Nằm ở <see cref="Response.Ingredients"/>.</item>
///         <item><b>Set menu/combo</b>: bỏ qua check station của parent; lấy các component
///         (<c>OrderItemDetail</c>) có <c>KitchenStationId</c> = station hiện tại, mỗi component tự expand
///         ingredient (HasRecipe → material qua BOM; IsStockable → chính nó). Nằm ở <see cref="Response.Components"/>.</item>
///     </list>
///     Quyền <c>order_item:process_return</c>.
/// </summary>
public static class GetReturnIngredients
{
    public sealed record Query(long OrderItemId) : IQuery<Response>;

    public sealed record Response(
        long OrderItemId,
        int ItemId,
        string ItemName,
        bool IsSetMenu,
        IReadOnlyList<Ingredient> Ingredients,   // món thường (rỗng nếu set menu)
        IReadOnlyList<Component> Components);     // set menu (rỗng nếu món thường)

    public sealed record Component(
        int OrderItemDetailId,
        int ItemId,
        string ItemName,
        IReadOnlyList<Ingredient> Ingredients);

    /// <summary>
    ///     <see cref="MaxQuantity" /> is the BOM-derived cap for this ingredient (base UoM) — same value
    ///     <c>ProcessReturnItem</c> enforces for partial restock (<see cref="IStockMovementService.GetReturnBreakdownAsync" />):
    ///     recipe material = BOM qty × |refund quantity|; stockable non-recipe item = the refund quantity itself.
    /// </summary>
    public sealed record Ingredient(int ItemId, string Code, string Name, string BaseUomCode, decimal MaxQuantity);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff, IStockMovementService stockMovement)
        : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            int? stationId = currentStaff.KitchenStationId;
            if (stationId is null) return Result.Failure<Response>(KitchenStationErrors.NotSelected);
            int station = stationId.Value;

            var orderItem = await db.OrderItems
                .AsNoTracking()
                .Where(o => o.Id == request.OrderItemId)
                .Select(o => new
                {
                    o.Id, o.ItemId, o.ItemName, o.KitchenStationId,
                    o.Item.HasRecipe, o.Item.IsStockable,
                    IsSetMenu = o.Item.SetMenu != null   // SetMenu row = marker "Item is a SET_MENU" (§29)
                })
                .FirstOrDefaultAsync(ct);
            if (orderItem is null) return Result.Failure<Response>(OrderItemErrors.NotFound);

            if (!orderItem.IsSetMenu)
            {
                // Món thường: phải thuộc station hiện tại.
                if (orderItem.KitchenStationId != station)
                    return Result.Failure<Response>(OrderItemErrors.WrongStation);

                var caps = CapsByItem(await stockMovement.GetReturnBreakdownAsync(orderItem.Id, ct));
                var ings = await BuildIngredientsAsync(orderItem.ItemId, orderItem.HasRecipe, orderItem.IsStockable, caps, ct);
                return Result.Success(new Response(orderItem.Id, orderItem.ItemId, orderItem.ItemName, false, ings, []));
            }

            // Set menu/combo: chỉ lấy component thuộc station hiện tại.
            var comps = await db.OrderItemDetails
                .AsNoTracking()
                .Where(d => d.OrderItemId == orderItem.Id && d.KitchenStationId == station)
                .Select(d => new { d.Id, d.ItemId, d.ItemName, d.Item.HasRecipe, d.Item.IsStockable })
                .ToListAsync(ct);

            var components = new List<Component>(comps.Count);
            foreach (var c in comps)
            {
                var caps = CapsByItem(await stockMovement.GetComponentReturnBreakdownAsync(c.Id, ct));
                var ings = await BuildIngredientsAsync(c.ItemId, c.HasRecipe, c.IsStockable, caps, ct);
                components.Add(new Component(c.Id, c.ItemId, c.ItemName, ings));
            }

            return Result.Success(new Response(orderItem.Id, orderItem.ItemId, orderItem.ItemName, true, [], components));
        }

        private static IReadOnlyDictionary<int, decimal> CapsByItem(IReadOnlyList<ReturnIngredient> caps) =>
            caps.ToDictionary(c => c.ItemId, c => c.BaseQty);

        /// <summary>HasRecipe → material qua BOM active; IsStockable non-recipe → chính nó; ngược lại rỗng.
        /// MaxQuantity lấy từ <paramref name="capByItem"/> (BOM × số lượng trả — 0 nếu không tìm thấy,
        /// không nên xảy ra vì cùng nguồn BOM với <see cref="IStockMovementService.GetReturnBreakdownAsync"/>).</summary>
        private async Task<IReadOnlyList<Ingredient>> BuildIngredientsAsync(
            int itemId, bool hasRecipe, bool isStockable, IReadOnlyDictionary<int, decimal> capByItem, CancellationToken ct)
        {
            if (hasRecipe)
            {
                var materials = await db.BomLines
                    .AsNoTracking()
                    .Where(bl => bl.SellableItemId == itemId && bl.IsActive)
                    .Select(bl => new
                    { bl.MaterialItemId, bl.MaterialItem.Code, bl.MaterialItem.Name, BaseUomCode = bl.MaterialItem.BaseUom.Code })
                    .ToListAsync(ct);
                return materials.DistinctBy(m => m.MaterialItemId)
                    .Select(m => new Ingredient(
                        m.MaterialItemId, m.Code, m.Name, m.BaseUomCode, capByItem.GetValueOrDefault(m.MaterialItemId)))
                    .ToList();
            }

            if (isStockable)
            {
                var items = await db.Items
                    .AsNoTracking()
                    .Where(i => i.Id == itemId)
                    .Select(i => new { i.Id, i.Code, i.Name, BaseUomCode = i.BaseUom.Code })
                    .ToListAsync(ct);
                return items
                    .Select(i => new Ingredient(i.Id, i.Code, i.Name, i.BaseUomCode, capByItem.GetValueOrDefault(i.Id)))
                    .ToList();
            }

            return [];
        }
    }
}
