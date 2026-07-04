using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;

namespace Rpom.Application.Kitchen.GetIngredients;

/// <summary>
///     Tồn kho của MỘT khu bếp (kitchen station) cho màn hình bếp/kho — gồm 2 nguồn, đều gắn với station
///     qua <c>Item.KitchenStationId</c>:
///     <list type="bullet">
///         <item><b>MENU_ITEM</b>: item <c>IsStockable=true</c> gán trực tiếp cho station → lấy chính nó.</item>
///         <item><b>MATERIAL</b>: nguyên liệu (qua BOM active) của các món <c>HasRecipe</c> gán cho station →
///         lấy các material đó.</item>
///     </list>
///     Mỗi dòng kèm tồn hiện tại (<c>CurrentQty</c>) + ngưỡng cảnh báo (<c>LowStockThreshold</c>).
///     <para>
///     Mở rộng: truyền <c>itemId</c> (menu item hoặc set component — đều là Item, thuộc station này) → tách
///     riêng các stockable item liên quan vào <see cref="Response.ItemStocks"/>: HasRecipe → material
///     của nó qua BOM; IsStockable → chính nó. Phần còn lại nằm ở <see cref="Response.OtherStocks"/> (không
///     trùng lặp). Không truyền → <c>OrderItemStocks</c> rỗng, tất cả nằm ở <c>OtherStocks</c>.
///     </para>
///     Permission <c>kds:view</c>.
/// </summary>
public static class GetIngredients
{
    public const string KindMaterial = "MATERIAL";
    public const string KindMenuItem = "MENU_ITEM";

    public sealed record Query(int? ItemId, string? Search, bool? IsActive)
        : IQuery<Response>;

    public sealed record Response(
        IReadOnlyList<StockItem> ItemStocks,
        IReadOnlyList<StockItem> OtherStocks);

    public sealed record StockItem(
        int Id,
        string Code,
        string Name,
        string BaseUomCode,
        string Kind,
        bool IsStockable,
        bool HasRecipe,
        bool IsActive,
        decimal CurrentQty,
        decimal? LowStockThreshold,
        bool IsLocked,
        int? PrimaryCategoryId,
        string? PrimaryCategoryName);

    internal sealed class Handler(IDbContext dbContext, ICurrentStaff currentStaff)
        : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            int? stationId = currentStaff.KitchenStationId;
            if (stationId is null)
                return Result.Failure<Response>(KitchenStationErrors.NotSelected);
            int station = stationId.Value;

            bool stationOk = await dbContext.KitchenStations
                .AsNoTracking()
                .AnyAsync(s => s.Id == station && s.IsActive, ct);
            if (!stationOk)
                return Result.Failure<Response>(KitchenStationErrors.NotFound);

            // Nếu truyền itemId (menu item / set component đều là Item) → xác định tập stockable item liên
            // quan để tách riêng: HasRecipe → material của nó qua BOM; IsStockable → chính nó.
            HashSet<int> relatedIds = [];
            if (request.ItemId is int itemId)
            {
                var item = await dbContext.Items
                    .AsNoTracking()
                    .Where(i => i.Id == itemId)
                    .Select(i => new { i.Id, i.KitchenStationId, i.HasRecipe, i.IsStockable })
                    .FirstOrDefaultAsync(ct);

                if (item is null)
                    return Result.Failure<Response>(ItemErrors.NotFound);
                if (item.KitchenStationId != station)
                    return Result.Failure<Response>(ItemErrors.WrongStation);

                if (item.HasRecipe)
                {
                    relatedIds = (await dbContext.BomLines
                        .AsNoTracking()
                        .Where(bl => bl.SellableItemId == item.Id && bl.IsActive)
                        .Select(bl => bl.MaterialItemId)
                        .Distinct()
                        .ToListAsync(ct)).ToHashSet();
                }
                else if (item.IsStockable)
                {
                    relatedIds = [item.Id];
                }
            }

            // Tập stockable item của station:
            //   (B) item stockable gán trực tiếp cho station (lấy chính nó), HOẶC
            //   (A) nguyên liệu tiêu thụ (qua BOM active) bởi món HasRecipe gán cho station.
            var q = dbContext.Items
                .AsNoTracking()
                .Where(x => x.IsStockable
                            && (x.KitchenStationId == station
                                || dbContext.BomLines.Any(bl =>
                                    bl.MaterialItemId == x.Id
                                    && bl.IsActive
                                    && bl.SellableItem.HasRecipe
                                    && bl.SellableItem.KitchenStationId == station)));

            if (request.IsActive.HasValue)
                q = q.Where(x => x.IsActive == request.IsActive.Value);

            if (!string.IsNullOrWhiteSpace(request.Search))
            {
                var s = request.Search.Trim().ToLower();
                q = q.Where(x => x.Code.ToLower().Contains(s) || x.Name.ToLower().Contains(s));
            }

            var rows = await q
                .OrderBy(x => x.Name)
                .Select(x => new StockItem(
                    x.Id,
                    x.Code,
                    x.Name,
                    x.BaseUom.Code,
                    x.KitchenStationId == station ? KindMenuItem : KindMaterial,
                    x.IsStockable,
                    x.HasRecipe,
                    x.IsActive,
                    dbContext.ItemStocks
                        .Where(st => st.ItemId == x.Id)
                        .Select(st => (decimal?)st.CurrentQty)
                        .FirstOrDefault() ?? 0m,
                    x.LowStockThreshold,
                    dbContext.IngredientLocks.Any(l => l.ItemId == x.Id)
                        || dbContext.ItemAreaLocks.Any(l => l.ItemId == x.Id),
                    x.ItemCategories.Where(ic => ic.IsMain).Select(ic => (int?)ic.CategoryId).FirstOrDefault(),
                    x.ItemCategories.Where(ic => ic.IsMain).Select(ic => ic.Category.Name).FirstOrDefault()))
                .ToListAsync(ct);

            var orderItemStocks = relatedIds.Count == 0
                ? []
                : rows.Where(r => relatedIds.Contains(r.Id)).ToList();
            var otherStocks = relatedIds.Count == 0
                ? rows
                : rows.Where(r => !relatedIds.Contains(r.Id)).ToList();

            return Result.Success(new Response(orderItemStocks, otherStocks));
        }
    }
}
