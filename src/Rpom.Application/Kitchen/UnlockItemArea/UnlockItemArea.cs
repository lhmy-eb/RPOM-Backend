using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;

namespace Rpom.Application.Kitchen.UnlockItemArea;

/// <summary>
///     Bếp mở lại "còn hàng" một món theo khu vực (F5) → DELETE <see cref="ItemAreaLock"/>.
///     Gate theo khu bếp của phiên; area phải phục vụ món. Chỉ gỡ khoá CHÍNH món được chọn — không
///     cascade set menu (theo thiết kế). Có thể lock/unlock cả Item set menu (station có tham gia set menu).
///     Phát <see cref="StaffNotification"/> tới counter của các area bị tác động. Quyền <c>item:toggle_availability</c>.
/// </summary>
public static class UnlockItemArea
{
    public sealed record Command(
        int ItemId,
        IReadOnlyList<int>? AreaIds,
        bool AllServingAreas,
        string? Note) : ICommand<Response>;

    public sealed record Response(
        int ItemId,
        IReadOnlyList<int> AffectedAreaIds,          // area đã unlock (đã notify)
        IReadOnlyList<int> NotifiedCounterIds,
        IReadOnlyList<BlockedArea> BlockedAreas);    // set menu: area KHÔNG unlock được + lý do (rỗng với item thường)

    /// <summary>1 area set menu chưa unlock được vì còn COMPONENT/CHOICE_CATEGORY khoá tại area đó.</summary>
    public sealed record BlockedArea(
        int AreaId,
        IReadOnlyList<LockedRef> Components,
        IReadOnlyList<LockedRef> ChoiceCategories);

    public sealed record LockedRef(int Id, string Name);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.ItemId).GreaterThan(0);
            RuleFor(x => x.Note).MaximumLength(200);
            RuleFor(x => x.AreaIds)
                .Must(ids => ids is { Count: > 0 })
                .When(x => !x.AllServingAreas)
                .WithMessage("Phải chọn ít nhất 1 khu vực, hoặc đặt allServingAreas = true.");
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            int? stationId = currentStaff.KitchenStationId;
            if (stationId is null) return Result.Failure<Response>(KitchenStationErrors.NotSelected);
            int station = stationId.Value;

            var resolved = await ItemAreaLockSupport.ResolveAsync(
                db, station, request.ItemId, request.AreaIds, request.AllServingAreas, ct);
            if (resolved.IsFailure) return Result.Failure<Response>(resolved.Error);
            (Item item, bool isSetMenu, List<int> targetAreaIds) = resolved.Value;

            // Set menu unlock theo TỪNG Area (không AllArea)
            if (isSetMenu && (request.AllServingAreas || targetAreaIds.Count != 1))
                return Result.Failure<Response>(Error.BadRequest(
                    "SetMenu.UnlockSingleArea",
                    "Mở khoá set menu chỉ áp dụng cho từng khu vực — hãy chọn đúng 1 khu (không dùng tất cả khu vực)."));

            DateTime now = clock.UtcNow;
            int staffId = currentStaff.StaffAccountId;

            List<ItemAreaLock> toRemove;
            IReadOnlyList<BlockedArea> blockedAreas = [];
            if (isSetMenu)
            {
                // Set menu: PARTIAL theo area. Area PASS guard (mọi COMPONENT available + mỗi CHOICE_CATEGORY
                // còn ≥1 option available) → unlock; area bị chặn → trả BlockedAreas kèm lý do. available =
                // không có dòng khoá cho item ở area đó (bất kể nguồn).
                var (okAreas, blocked) = await EvaluateSetMenuUnlockAsync(item.Id, targetAreaIds, ct);
                blockedAreas = blocked;
                toRemove = okAreas.Count == 0
                    ? []
                    : await db.ItemAreaLocks
                        .Where(l => l.ItemId == item.Id && okAreas.Contains(l.AreaId))
                        .ToListAsync(ct);
            }
            else
            {
                // Item thường: còn Ingredient (BOM material) đang khoá → reject 409 + list; phải UnlockIngredient trước 
                var lockedMats = await db.BomLines
                    .Where(bl => bl.SellableItemId == item.Id && bl.IsActive
                                 && db.IngredientLocks.Any(il => il.ItemId == bl.MaterialItemId))
                    .Select(bl => new { bl.MaterialItemId, bl.MaterialItem.Name })
                    .Distinct()
                    .ToListAsync(ct);
                if (lockedMats.Count > 0)
                    return Result.Failure<Response>(Error.Conflict(
                        "Item.IngredientsNotAvailable",
                        "Món còn hết hàng do nguyên liệu — hãy mở nguyên liệu trước: "
                        + string.Join(", ", lockedMats.Select(m => $"{m.Name}(#{m.MaterialItemId})"))));

                // Chỉ còn khoá F5 → gỡ dòng F5 ở target area.
                toRemove = await db.ItemAreaLocks
                    .Where(l => l.ItemId == item.Id && targetAreaIds.Contains(l.AreaId) && !l.IsIngredientLock)
                    .ToListAsync(ct);
            }

            var affectedPairs = toRemove.Select(l => (l.ItemId, l.AreaId)).ToList();
            if (affectedPairs.Count == 0)
            {
                // Không gỡ được dòng nào = thao tác thất bại → 409. Đưa lý do vào message.
                if (isSetMenu && blockedAreas.Count > 0)
                {
                    string detail = string.Join("; ", blockedAreas.Select(b =>
                        $"khu #{b.AreaId}: " + string.Join(", ",
                            b.Components.Select(c => $"{c.Name}(#{c.Id})")
                                .Concat(b.ChoiceCategories.Select(cc => $"nhóm {cc.Name}(#{cc.Id})")))));
                    return Result.Failure<Response>(Error.Conflict(
                        "SetMenu.ComponentsLocked",
                        "Chưa mở được set menu — còn thành phần/nhóm lựa chọn đang khoá: " + detail));
                }
                return Result.Failure<Response>(Error.Conflict(
                    "ItemAreaLock.NothingToUnlock",
                    "Không có dòng khoá nào để mở ở khu vực đã chọn (món có thể đã còn hàng sẵn)."));
            }

            db.ItemAreaLocks.RemoveRange(toRemove);

            var notifiedCounterIds = await ItemAreaLockSupport.EmitAsync(
                db, false, item, affectedPairs, staffId, now, request.Note, ct);

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Menu, $"ItemAreaLock.Unlock(id={item.Id})", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"ItemAreaLock.Unlock(id={item.Id})", ct);
            await versionService.BumpAsync(VersionScopes.Kitchen, $"ItemAreaLock.Unlock(id={item.Id})", ct);

            var affectedAreaIds = affectedPairs.Select(p => p.AreaId).Distinct().ToList();
            return Result.Success(new Response(item.Id, affectedAreaIds, notifiedCounterIds, blockedAreas));
        }

        /// <summary>
        ///     Đánh giá per-area cho unlock set menu. Area PASS = không COMPONENT nào khoá + mỗi CHOICE_CATEGORY
        ///     còn ≥1 option available tại area đó. Trả (OkAreas, Blocked) — Blocked kèm list component/CC còn khoá.
        /// </summary>
        private async Task<(List<int> OkAreas, List<BlockedArea> Blocked)> EvaluateSetMenuUnlockAsync(
            int setMenuItemId, List<int> targetAreaIds, CancellationToken ct)
        {
            var componentItemIds = await db.SetMenuDetails
                .Where(d => d.SetMenuItemId == setMenuItemId && d.DetailType == SetMenuDetailType.Component
                            && d.ComponentItemId != null)
                .Select(d => d.ComponentItemId!.Value).Distinct().ToListAsync(ct);
            var ccIds = await db.SetMenuDetails
                .Where(d => d.SetMenuItemId == setMenuItemId && d.DetailType == SetMenuDetailType.ChoiceCategory
                            && d.ChoiceCategoryId != null)
                .Select(d => d.ChoiceCategoryId!.Value).Distinct().ToListAsync(ct);

            var optionsByCc = ccIds.Count == 0
                ? new Dictionary<int, List<int>>()
                : (await db.Modifiers.Where(m => ccIds.Contains(m.ChoiceCategoryId))
                        .Select(m => new { m.ChoiceCategoryId, m.ItemId }).ToListAsync(ct))
                    .GroupBy(x => x.ChoiceCategoryId).ToDictionary(g => g.Key, g => g.Select(x => x.ItemId).Distinct().ToList());

            var checkItemIds = componentItemIds.Concat(optionsByCc.Values.SelectMany(x => x)).Distinct().ToList();
            var lockedPairs = checkItemIds.Count == 0
                ? []
                : (await db.ItemAreaLocks
                        .Where(l => checkItemIds.Contains(l.ItemId) && targetAreaIds.Contains(l.AreaId))
                        .Select(l => new { l.ItemId, l.AreaId }).ToListAsync(ct))
                    .Select(l => (l.ItemId, l.AreaId)).ToHashSet();

            var compNames = componentItemIds.Count == 0
                ? new Dictionary<int, string>()
                : (await db.Items.Where(i => componentItemIds.Contains(i.Id))
                        .Select(i => new { i.Id, i.Name }).ToListAsync(ct))
                    .ToDictionary(x => x.Id, x => x.Name);
            var ccNames = ccIds.Count == 0
                ? new Dictionary<int, string>()
                : (await db.ChoiceCategories.Where(c => ccIds.Contains(c.Id))
                        .Select(c => new { c.Id, c.Name }).ToListAsync(ct))
                    .ToDictionary(x => x.Id, x => x.Name);

            var okAreas = new List<int>();
            var blocked = new List<BlockedArea>();
            foreach (int a in targetAreaIds)
            {
                var blockedComps = componentItemIds.Where(c => lockedPairs.Contains((c, a))).ToList();
                var blockedCcs = ccIds.Where(cc =>
                {
                    var opts = optionsByCc.GetValueOrDefault(cc) ?? [];
                    return opts.Count > 0 && opts.All(o => lockedPairs.Contains((o, a)));
                }).ToList();

                if (blockedComps.Count == 0 && blockedCcs.Count == 0)
                {
                    okAreas.Add(a);
                }
                else
                {
                    blocked.Add(new BlockedArea(a,
                        blockedComps.Select(c => new LockedRef(c, compNames.GetValueOrDefault(c, ""))).ToList(),
                        blockedCcs.Select(cc => new LockedRef(cc, ccNames.GetValueOrDefault(cc, ""))).ToList()));
                }
            }

            return (okAreas, blocked);
        }
    }
}
