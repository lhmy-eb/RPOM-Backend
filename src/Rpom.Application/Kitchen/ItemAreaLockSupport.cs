using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;

namespace Rpom.Application.Kitchen;

/// <summary>
///     Shared plumbing for the F5 out-of-stock lock/unlock use cases (LockItemArea / UnlockItemArea):
///     station gating + target-area resolution, serving-area lookup, and notification/audit emission.
///     Situation-specific rules (e.g. set-menu cascade) live in each use case, not here.
/// </summary>
internal static class ItemAreaLockSupport
{
    public sealed record Resolved(Item Item, bool IsSetMenu, List<int> TargetAreaIds);

    /// <summary>
    ///     Validate the item + station gate (normal item = own station; set menu = station must have a
    ///     COMPONENT/MODIFIER in it) and resolve the effective target areas.
    /// </summary>
    public static async Task<Result<Resolved>> ResolveAsync(
        IDbContext db, int station, int itemId,
        IReadOnlyList<int>? areaIds, bool allServingAreas, CancellationToken ct)
    {
        Item? item = await db.Items.FirstOrDefaultAsync(x => x.Id == itemId, ct);
        if (item is null) return Result.Failure<Resolved>(ItemErrors.NotFound);

        bool isSetMenu = await db.SetMenus.AnyAsync(s => s.ItemId == item.Id, ct);
        if (isSetMenu)
        {
            // Set menu KitchenStationId = null → gate theo "station có tham gia set menu".
            bool involved = await db.SetMenuDetails.AnyAsync(d => d.SetMenuItemId == item.Id
                && ((d.DetailType == SetMenuDetailType.Component
                     && d.ComponentItem!.KitchenStationId == station)
                    || (d.DetailType == SetMenuDetailType.ChoiceCategory
                        && d.ChoiceCategory!.Modifiers.Any(m => m.Item.KitchenStationId == station))), ct);
            if (!involved) return Result.Failure<Resolved>(ItemErrors.WrongStation);
        }
        else
        {
            if (item.KitchenStationId is null) return Result.Failure<Resolved>(ItemErrors.NotKitchenRouted);
            if (item.KitchenStationId != station) return Result.Failure<Resolved>(ItemErrors.WrongStation);
        }

        var serving = (await ServingAreasAsync(db, [item.Id], ct)).GetValueOrDefault(item.Id) ?? [];

        List<int> target;
        if (allServingAreas)
        {
            target = serving.ToList();
        }
        else
        {
            target = (areaIds ?? []).Distinct().ToList();
            if (target.Any(a => !serving.Contains(a)))
                return Result.Failure<Resolved>(ItemErrors.AreaNotServing);
        }

        return Result.Success(new Resolved(item, isSetMenu, target));
    }

    /// <summary>
    ///     Với mỗi item → tập area đang phục vụ nó: category của món + tổ tiên (Category.Path) →
    ///     AreaMenuCategory → Area.
    /// </summary>
    public static async Task<Dictionary<int, HashSet<int>>> ServingAreasAsync(
        IDbContext db, List<int> itemIds, CancellationToken ct)
    {
        if (itemIds.Count == 0) return [];

        var itemCats = await db.ItemCategories
            .Where(ic => itemIds.Contains(ic.ItemId))
            .Select(ic => new { ic.ItemId, ic.CategoryId })
            .ToListAsync(ct);

        var catIds = itemCats.Select(x => x.CategoryId).Distinct().ToList();
        var catPaths = (await db.Categories
                .Where(c => catIds.Contains(c.Id))
                .Select(c => new { c.Id, c.Path }).ToListAsync(ct))
            .ToDictionary(c => c.Id, c => c.Path);

        var allMenuCatIds = catPaths.Values
            .SelectMany(p => p.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse))
            .Distinct().ToList();
        var areasByMenuCat = (await db.AreaMenuCategories
                .Where(x => allMenuCatIds.Contains(x.CategoryId))
                .Select(x => new { x.CategoryId, x.AreaId }).ToListAsync(ct))
            .GroupBy(x => x.CategoryId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.AreaId).ToHashSet());

        var result = new Dictionary<int, HashSet<int>>();
        foreach (var g in itemCats.GroupBy(x => x.ItemId))
        {
            var areas = new HashSet<int>();
            foreach (int cat in g.Select(x => x.CategoryId).Distinct())
            {
                if (!catPaths.TryGetValue(cat, out var path)) continue;
                foreach (int mc in path.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse))
                    if (areasByMenuCat.TryGetValue(mc, out var ars))
                        areas.UnionWith(ars);
            }
            result[g.Key] = areas;
        }
        return result;
    }

    /// <summary>
    ///     Phát StaffNotification cho từng cặp (món, area) bị tác động — GIỮ NGUYÊN format
    ///     ("Item X hết hàng/còn hàng tại {Area}" → counter của Area). Trả về counterId đã báo. Không SaveChanges.
    /// </summary>
    public static async Task<IReadOnlyList<int>> NotifyAsync(
        IDbContext db, bool lockAction,
        IReadOnlyList<(int ItemId, int AreaId)> affectedPairs,
        int staffId, DateTime now, string? note, CancellationToken ct)
    {
        if (affectedPairs.Count == 0) return [];

        var affectedItemIds = affectedPairs.Select(p => p.ItemId).Distinct().ToList();
        var affectedAreaIds = affectedPairs.Select(p => p.AreaId).Distinct().ToList();

        var itemNames = (await db.Items
                .Where(i => affectedItemIds.Contains(i.Id))
                .Select(i => new { i.Id, i.Name }).ToListAsync(ct))
            .ToDictionary(i => i.Id, i => i.Name);
        var areaInfo = (await db.Areas
                .Where(a => affectedAreaIds.Contains(a.Id))
                .Select(a => new { a.Id, a.Name, a.CounterId }).ToListAsync(ct))
            .ToDictionary(a => a.Id);

        string title = lockAction ? "Hết hàng" : "Còn hàng trở lại";
        string type = lockAction
            ? StaffNotificationType.ItemOutOfStock
            : StaffNotificationType.ItemBackInStock;
        string noteSuffix = string.IsNullOrWhiteSpace(note) ? "" : $" ({note.Trim()})";

        foreach (var (itemId, areaId) in affectedPairs)
        {
            var area = areaInfo[areaId];
            string name = itemNames.GetValueOrDefault(itemId, "");
            string body = (lockAction
                ? $"{name} đã hết hàng tại {area.Name} — không nhận thêm vào đơn mới."
                : $"{name} đã có hàng trở lại tại {area.Name}.") + noteSuffix;

            db.StaffNotifications.Add(new StaffNotification
            {
                CounterId = area.CounterId,
                AreaId = area.Id,
                Type = type,
                Title = title,
                Body = body,
                RefItemId = itemId,
                CreatedByStaffId = staffId,
                CreatedAt = now,
            });
        }

        return affectedPairs.Select(p => areaInfo[p.AreaId].CounterId).Distinct().ToList();
    }

    /// <summary><see cref="NotifyAsync"/> + 1 AuditLog (ITEM_LOCK/UNLOCK) cho món chính. Không SaveChanges.</summary>
    public static async Task<IReadOnlyList<int>> EmitAsync(
        IDbContext db, bool lockAction, Item primaryItem,
        IReadOnlyList<(int ItemId, int AreaId)> affectedPairs,
        int staffId, DateTime now, string? note, CancellationToken ct)
    {
        var notified = await NotifyAsync(db, lockAction, affectedPairs, staffId, now, note, ct);

        var affectedItemIds = affectedPairs.Select(p => p.ItemId).Distinct().ToList();
        var lockedSetMenuItemIds = affectedItemIds.Where(id => id != primaryItem.Id).ToList();
        var primaryAreaIds = affectedPairs.Where(p => p.ItemId == primaryItem.Id).Select(p => p.AreaId).ToList();
        string title = lockAction ? "Hết hàng" : "Còn hàng trở lại";

        StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);
        db.AuditLogs.Add(new AuditLog
        {
            EntityType = nameof(Item),
            EntityId = primaryItem.Id,
            Action = lockAction ? "ITEM_LOCK" : "ITEM_UNLOCK",
            ActorStaffAccountId = staffId,
            ActorFullName = staff.FullName,
            Timestamp = now,
            Summary = $"{title}: {primaryItem.Code} | area [{string.Join(",", primaryAreaIds)}]"
                      + (lockedSetMenuItemIds.Count > 0 ? $" | set menu [{string.Join(",", lockedSetMenuItemIds)}]" : "")
                      + (string.IsNullOrWhiteSpace(note) ? "" : $" | {note.Trim()}"),
        });

        return notified;
    }

    /// <summary>
    ///     Thêm cặp (setMenuItemId, areaId) cần khoá vào <paramref name="pairs"/> khi các món trong
    ///     <paramref name="inflight"/> là COMPONENT / MODIFIER của set menu. <paramref name="inflight"/> = các
    ///     (item,area) đang được khoá trong thao tác này (dùng cho check MODIFIER "mọi option đã khoá", tính
    ///     cả DB lẫn in-flight). Dùng chung cho LockItemArea + LockIngredient.
    /// </summary>
    public static async Task AddContainingSetMenuLocksAsync(
        IDbContext db, IReadOnlyCollection<(int ItemId, int AreaId)> inflight,
        HashSet<(int, int)> pairs, CancellationToken ct)
    {
        if (inflight.Count == 0) return;
        var triggerItemIds = inflight.Select(p => p.ItemId).Distinct().ToList();
        var lockedAreasByItem = inflight.GroupBy(p => p.ItemId)
            .ToDictionary(g => g.Key, g => g.Select(p => p.AreaId).ToHashSet());

        var componentLinks = await db.SetMenuDetails
            .Where(d => d.DetailType == SetMenuDetailType.Component && d.ComponentItemId != null
                        && triggerItemIds.Contains(d.ComponentItemId.Value))
            .Select(d => new { d.SetMenuItemId, ComponentItemId = d.ComponentItemId!.Value })
            .ToListAsync(ct);

        var triggerCcIds = await db.Modifiers
            .Where(m => triggerItemIds.Contains(m.ItemId))
            .Select(m => m.ChoiceCategoryId).Distinct().ToListAsync(ct);
        var ccSetMenuLinks = triggerCcIds.Count == 0
            ? []
            : await db.SetMenuDetails
                .Where(d => d.DetailType == SetMenuDetailType.ChoiceCategory && d.ChoiceCategoryId != null
                            && triggerCcIds.Contains(d.ChoiceCategoryId.Value))
                .Select(d => new { d.SetMenuItemId, ChoiceCategoryId = d.ChoiceCategoryId!.Value })
                .ToListAsync(ct);

        var allSetMenuIds = componentLinks.Select(x => x.SetMenuItemId)
            .Concat(ccSetMenuLinks.Select(x => x.SetMenuItemId)).Distinct().ToList();
        if (allSetMenuIds.Count == 0) return;
        var serving = await ServingAreasAsync(db, allSetMenuIds, ct);

        // COMPONENT: component out ở area a (giao serving của set menu) → khoá set menu ở a.
        foreach (var link in componentLinks)
        {
            var smAreas = serving.GetValueOrDefault(link.SetMenuItemId) ?? [];
            var compAreas = lockedAreasByItem.GetValueOrDefault(link.ComponentItemId) ?? [];
            foreach (int a in compAreas)
                if (smAreas.Contains(a)) pairs.Add((link.SetMenuItemId, a));
        }

        if (ccSetMenuLinks.Count == 0) return;

        // MODIFIER: per-area, khoá set menu nếu MỌI option của CC đã khoá (DB) hoặc đang khoá (inflight).
        var ccIds = ccSetMenuLinks.Select(x => x.ChoiceCategoryId).Distinct().ToList();
        var optionsByCc = (await db.Modifiers
                .Where(m => ccIds.Contains(m.ChoiceCategoryId))
                .Select(m => new { m.ChoiceCategoryId, m.ItemId }).ToListAsync(ct))
            .GroupBy(x => x.ChoiceCategoryId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.ItemId).Distinct().ToList());

        // Chỉ đếm khoá áp SET MENU (AppliesToSetMenu) — khoá bán lẻ (à-la-carte-only) không tính là
        // "option đã khoá" cho việc khoá lây set menu. inflight của thao tác này đều là khoá set-menu-scope.
        var allOptionItemIds = optionsByCc.Values.SelectMany(x => x).Distinct().ToList();
        var optionLocks = (await db.ItemAreaLocks
                .Where(l => allOptionItemIds.Contains(l.ItemId) && l.AppliesToSetMenu)
                .Select(l => new { l.ItemId, l.AreaId }).ToListAsync(ct))
            .Select(l => (l.ItemId, l.AreaId)).ToHashSet();
        foreach (var p in inflight) optionLocks.Add(p);
        var inflightAreas = inflight.Select(p => p.AreaId).Distinct().ToHashSet();

        foreach (var link in ccSetMenuLinks)
        {
            var options = optionsByCc.GetValueOrDefault(link.ChoiceCategoryId) ?? [];
            if (options.Count == 0) continue;
            var smAreas = serving.GetValueOrDefault(link.SetMenuItemId) ?? [];
            foreach (int a in smAreas)
            {
                if (!inflightAreas.Contains(a)) continue;
                if (options.All(o => optionLocks.Contains((o, a)))) pairs.Add((link.SetMenuItemId, a));
            }
        }
    }
}
