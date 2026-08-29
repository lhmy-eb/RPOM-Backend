using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;

namespace Rpom.Application.Kitchen.GetKitchenMenu;
public static class GetKitchenMenu
{
    public sealed record Query(int AreaId) : IQuery<Response>;

    public sealed record Response(
        int AreaId,
        string AreaName,
        int KitchenStationId,
        IReadOnlyList<MenuCategory> Categories,
        IReadOnlyList<MenuItem> Items);

    public sealed record MenuCategory(
        int CategoryId,
        string Code,
        string Name,
        int? ParentId,
        string Path,
        short DisplayOrder);

    public sealed record MenuItem(
        int ItemId,
        string Code,
        string Name,
        string? Description,
        string? ImageUrl,
        string UomCode,
        string UomName,
        IReadOnlyList<int> CategoryIds,
        bool IsStockable,
        bool IsSetMenu,          // set menu/combo (chứa component thuộc station này) — không nấu trực tiếp
        // Hai kiểu món con của set menu, tách riêng vì HỆ QUẢ khi khoá khác nhau: khoá một COMPONENT
        // khoá luôn cả combo, còn khoá một option chỉ bỏ lựa chọn đó — combo chỉ ngừng bán khi mọi
        // option của nhóm đều bị khoá. Màn khoá món gộp cả hai để quyết định hiện badge/checkbox, và
        // dùng phần tách để nói đúng hệ quả cho từng combo. Rỗng với món đơn.
        IReadOnlyList<int> ComponentItemIds,  // SetMenuDetail(COMPONENT).ComponentItemId
        IReadOnlyList<int> ModifierItemIds,   // option của SetMenuDetail(CHOICE_CATEGORY), qua Modifier
        bool InStock,
        bool IsLocked,
        string? LockNote,
        DateTime? LockedAt);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff)
        : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            int? stationId = currentStaff.KitchenStationId;
            if (stationId is null) return Result.Failure<Response>(KitchenStationErrors.NotSelected);

            var area = await db.Areas
                .Where(a => a.Id == request.AreaId)
                .Select(a => new { a.Id, a.Name })
                .FirstOrDefaultAsync(ct);
            if (area is null) return Result.Failure<Response>(AreaErrors.NotFound);

            // 1. Categories visible cho area (junction + subtree qua Path prefix) + tổ tiên.
            List<string> areaCategoryPaths = await db.AreaMenuCategories
                .Where(amc => amc.AreaId == area.Id)
                .Select(amc => amc.Category.Path)
                .ToListAsync(ct);

            var allCategories = await db.Categories
                .Where(c => c.IsActive)
                .Select(c => new { c.Id, c.Code, c.Name, c.ParentId, c.Path, c.DisplayOrder })
                .ToListAsync(ct);

            var visibleCategories = allCategories
                .Where(c => areaCategoryPaths.Any(p => c.Path.StartsWith(p)))
                .ToList();
            var ancestorIds = visibleCategories
                .SelectMany(c => c.Path.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse))
                .Distinct().ToHashSet();
            visibleCategories.AddRange(allCategories
                .Where(c => ancestorIds.Contains(c.Id) && visibleCategories.All(vc => vc.Id != c.Id)));
            var visibleCategoryIds = visibleCategories.Select(c => c.Id).ToHashSet();

            // 2. Items trong các category đó, active, VÀ liên quan khu bếp của phiên:
            //    (a) món đơn thuộc station (KitchenStationId), hoặc
            //    (b) set menu/combo có ít nhất 1 COMPONENT hoặc 1 option MODIFIER thuộc station này.
            //        Cùng điều kiện mà ItemAreaLockSupport.ResolveAsync dùng để cho phép khoá một set
            //        menu (:33-39) — trước đây chỉ xét COMPONENT nên có combo khoá được qua API mà
            //        không bao giờ hiện trên màn khoá của bếp.
            var itemCategoryLinks = await db.ItemCategories
                .Where(ic => visibleCategoryIds.Contains(ic.CategoryId))
                .Select(ic => new { ic.ItemId, ic.CategoryId })
                .ToListAsync(ct);
            var itemIds = itemCategoryLinks.Select(l => l.ItemId).Distinct().ToList();

            var items = await db.Items
                .Where(i => itemIds.Contains(i.Id) && i.IsActive
                            && (i.KitchenStationId == stationId.Value
                                || db.SetMenuDetails.Any(d =>
                                    d.SetMenuItemId == i.Id
                                    && ((d.DetailType == SetMenuDetailType.Component
                                         && d.ComponentItem!.KitchenStationId == stationId.Value)
                                        || (d.DetailType == SetMenuDetailType.ChoiceCategory
                                            && d.ChoiceCategory!.Modifiers.Any(m =>
                                                m.Item.KitchenStationId == stationId.Value))))))
                .Select(i => new
                {
                    i.Id,
                    i.Code,
                    i.Name,
                    i.Description,
                    i.ImageUrl,
                    UomCode = i.BaseUom.Code,
                    UomName = i.BaseUom.Name,
                    i.IsStockable,
                    IsSetMenu = i.SetMenu != null
                })
                .ToListAsync(ct);
            var realItemIds = items.Select(i => i.Id).ToList();

            // 3. Tồn kho (cho món stockable) + khoá tại area này.
            var stockAvail = (await db.ItemStocks
                    .Where(s => realItemIds.Contains(s.ItemId))
                    .Select(s => new { s.ItemId, Available = s.CurrentQty - s.ReservedQty > 0 })
                    .ToListAsync(ct))
                .ToDictionary(s => s.ItemId, s => s.Available);

            var locks = await db.ItemAreaLocks
                .Where(l => l.AreaId == area.Id && realItemIds.Contains(l.ItemId))
                .Select(l => new { l.ItemId, l.Note, l.LockedAt })
                .ToListAsync(ct);
            var lockByItem = locks.ToDictionary(l => l.ItemId);

            // Món con của các set menu trả về — KDS cần để biết món nào thuộc combo nào, và thuộc theo
            // kiểu gì. Thiếu một option ở đây thì FE không dựng được quan hệ, checkbox không hiện, cờ
            // LockContainingSetMenus không được gửi, dòng khoá rơi về AppliesToSetMenu=false và cashier
            // không đổi gì. Trả riêng hai kiểu vì hệ quả khi khoá khác nhau (xem chú thích ở MenuItem).
            var setMenuIds = items.Where(i => i.IsSetMenu).Select(i => i.Id).ToList();

            var componentIdsBySet = setMenuIds.Count == 0
                ? []
                : (await db.SetMenuDetails
                        .Where(d => setMenuIds.Contains(d.SetMenuItemId)
                                    && d.DetailType == SetMenuDetailType.Component
                                    && d.ComponentItemId != null)
                        .Select(d => new { d.SetMenuItemId, ItemId = d.ComponentItemId!.Value })
                        .ToListAsync(ct))
                    .GroupBy(x => x.SetMenuItemId)
                    .ToDictionary(g => g.Key, g => g.Select(x => x.ItemId).Distinct().ToList());

            var modifierIdsBySet = setMenuIds.Count == 0
                ? []
                : (await db.SetMenuDetails
                        .Where(d => setMenuIds.Contains(d.SetMenuItemId)
                                    && d.DetailType == SetMenuDetailType.ChoiceCategory
                                    && d.ChoiceCategoryId != null
                                    && d.ChoiceCategory!.IsActive)
                        .SelectMany(d => d.ChoiceCategory!.Modifiers
                            .Where(m => m.IsActive)
                            .Select(m => new { d.SetMenuItemId, m.ItemId }))
                        .ToListAsync(ct))
                    .GroupBy(x => x.SetMenuItemId)
                    .ToDictionary(g => g.Key, g => g.Select(x => x.ItemId).Distinct().ToList());

            var categoryIdsByItem = itemCategoryLinks
                .Where(l => realItemIds.Contains(l.ItemId))
                .GroupBy(l => l.ItemId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.CategoryId).Distinct().ToList());

            var itemDtos = items.Select(i =>
            {
                bool inStock = !i.IsStockable || stockAvail.GetValueOrDefault(i.Id, true);
                lockByItem.TryGetValue(i.Id, out var lk);
                return new MenuItem(
                    i.Id, i.Code, i.Name, i.Description, i.ImageUrl, i.UomCode, i.UomName,
                    categoryIdsByItem.GetValueOrDefault(i.Id) ?? [],
                    i.IsStockable, i.IsSetMenu,
                    componentIdsBySet.GetValueOrDefault(i.Id) ?? [],
                    modifierIdsBySet.GetValueOrDefault(i.Id) ?? [],
                    inStock,
                    lk is not null, lk?.Note, lk?.LockedAt);
            }).ToList();

            // Chỉ giữ category có item của bếp (để bếp không thấy nhánh rỗng); kèm tổ tiên của chúng.
            var keepCatIds = categoryIdsByItem.Values.SelectMany(x => x).ToHashSet();
            var keepWithAncestors = visibleCategories
                .Where(c => keepCatIds.Contains(c.Id))
                .SelectMany(c => c.Path.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse))
                .ToHashSet();
            var categoryDtos = visibleCategories
                .Where(c => keepWithAncestors.Contains(c.Id))
                .OrderBy(c => c.DisplayOrder)
                .Select(c => new MenuCategory(c.Id, c.Code, c.Name, c.ParentId, c.Path, c.DisplayOrder))
                .ToList();

            return Result.Success(new Response(
                area.Id, area.Name, stationId.Value, categoryDtos, itemDtos));
        }
    }
}
