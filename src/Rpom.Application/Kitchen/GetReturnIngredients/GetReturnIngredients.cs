using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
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

    public sealed record Ingredient(int ItemId, string Code, string Name, string BaseUomCode);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff)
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

                var ings = await BuildIngredientsAsync(orderItem.ItemId, orderItem.HasRecipe, orderItem.IsStockable, ct);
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
                var ings = await BuildIngredientsAsync(c.ItemId, c.HasRecipe, c.IsStockable, ct);
                components.Add(new Component(c.Id, c.ItemId, c.ItemName, ings));
            }

            return Result.Success(new Response(orderItem.Id, orderItem.ItemId, orderItem.ItemName, true, [], components));
        }

        /// <summary>HasRecipe → material qua BOM active; IsStockable non-recipe → chính nó; ngược lại rỗng.</summary>
        private async Task<IReadOnlyList<Ingredient>> BuildIngredientsAsync(
            int itemId, bool hasRecipe, bool isStockable, CancellationToken ct)
        {
            if (hasRecipe)
            {
                var materials = await db.BomLines
                    .AsNoTracking()
                    .Where(bl => bl.SellableItemId == itemId && bl.IsActive)
                    .Select(bl => new Ingredient(
                        bl.MaterialItemId, bl.MaterialItem.Code, bl.MaterialItem.Name, bl.MaterialItem.BaseUom.Code))
                    .ToListAsync(ct);
                return materials.DistinctBy(m => m.ItemId).ToList();
            }

            if (isStockable)
            {
                return await db.Items
                    .AsNoTracking()
                    .Where(i => i.Id == itemId)
                    .Select(i => new Ingredient(i.Id, i.Code, i.Name, i.BaseUom.Code))
                    .ToListAsync(ct);
            }

            return [];
        }
    }
}
