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

namespace Rpom.Application.Kitchen.LockItemArea;

/// <summary>
///     Bếp đánh "hết hàng" một món theo khu vực (F5) → INSERT <see cref="ItemAreaLock"/>.
///     Gate theo khu bếp của phiên; area phải phục vụ món.
///     <para>
///     <b>LockContainingSetMenus</b>=true: khoá lây các set menu chứa món —
///     COMPONENT → khoá set menu ở area đã chọn (giao area phục vụ); MODIFIER → chỉ khoá set menu ở area mà
///     MỌI option của choice-category đó đã khoá (per-area). Set menu khoá theo Item nên mọi khu bếp đều thấy.
///     </para>
///     Phát <see cref="StaffNotification"/> tới counter của các area bị tác động. Quyền <c>item:toggle_availability</c>.
/// </summary>
public static class LockItemArea
{
    public sealed record Command(
        int ItemId,
        IReadOnlyList<int>? AreaIds,
        bool AllServingAreas,
        bool LockContainingSetMenus,
        string? Note) : ICommand<Response>;

    public sealed record Response(
        int ItemId,
        IReadOnlyList<int> AffectedAreaIds,        // area đổi trạng thái cho chính món được chọn
        IReadOnlyList<int> LockedSetMenuItemIds,   // set menu bị khoá lây
        IReadOnlyList<int> NotifiedCounterIds);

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
            (Item item, _, List<int> targetAreaIds) = resolved.Value;

            // Không cho khoá thủ công (F5) khi món đang bị khoá do nguyên liệu — chỉ xét ĐÚNG các area
            // đang thao tác. Với món thường thì LockIngredient khoá mọi serving area nên hai cách hiểu như
            // nhau, nhưng cascade set menu là THEO TỪNG AREA (AddContainingSetMenuLocksAsync chỉ khoá set
            // menu ở compAreas ∩ smAreas), nên một set menu có thể bị khoá do nguyên liệu ở khu này mà tự
            // do ở khu kia. Hỏi "có dòng nào ở bất kỳ khu nào không" sẽ chặn nhầm cả những khu còn tự do.
            bool ingredientLocked = await db.ItemAreaLocks
                .AnyAsync(l => l.ItemId == item.Id && l.IsIngredientLock
                               && targetAreaIds.Contains(l.AreaId), ct);
            if (ingredientLocked)
                return Result.Failure<Response>(Error.Conflict(
                    "Item.LockedByIngredient",
                    "Món này đang hết hàng do nguyên liệu — được khoá tự động, không cần/không thể khoá thủ công."));

            DateTime now = clock.UtcNow;
            int staffId = currentStaff.StaffAccountId;

            var wanted = new HashSet<(int ItemId, int AreaId)>();
            foreach (int a in targetAreaIds) wanted.Add((item.Id, a));

            if (request.LockContainingSetMenus)
                await ItemAreaLockSupport.AddContainingSetMenuLocksAsync(db, wanted.ToList(), wanted, ct);

            var wantedItemIds = wanted.Select(p => p.ItemId).Distinct().ToList();
            var existing = (await db.ItemAreaLocks
                    .Where(l => wantedItemIds.Contains(l.ItemId) && targetAreaIds.Contains(l.AreaId))
                    .Select(l => new { l.ItemId, l.AreaId })
                    .ToListAsync(ct))
                .Select(l => (l.ItemId, l.AreaId)).ToHashSet();

            var affectedPairs = wanted.Where(p => !existing.Contains(p)).ToList();

            // Khoá kèm set menu: nâng cấp scope cho dòng khoá F5 đã có (à-la-carte-only → áp cả set menu),
            // vì 1 (item,area) chỉ có 1 dòng khoá (PK) nên không thể tạo mới.
            int upgraded = 0;
            if (request.LockContainingSetMenus && existing.Count > 0)
            {
                var toUpgrade = await db.ItemAreaLocks
                    .Where(l => wantedItemIds.Contains(l.ItemId) && targetAreaIds.Contains(l.AreaId)
                                && !l.IsIngredientLock && !l.AppliesToSetMenu)
                    .ToListAsync(ct);
                foreach (ItemAreaLock l in toUpgrade) l.AppliesToSetMenu = true;
                upgraded = toUpgrade.Count;
            }

            if (affectedPairs.Count == 0 && upgraded == 0)
                return Result.Success(new Response(item.Id, [], [], []));

            foreach (var (itemId, areaId) in affectedPairs)
            {
                db.ItemAreaLocks.Add(new ItemAreaLock
                {
                    ItemId = itemId,
                    AreaId = areaId,
                    LockedByStaffId = staffId,
                    Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
                    LockedAt = now,
                    // Cascade chỉ chạy khi LockContainingSetMenus=true → mọi dòng tạo lúc đó đều áp set menu;
                    // khi =false chỉ có dòng của chính item, à-la-carte-only.
                    AppliesToSetMenu = request.LockContainingSetMenus,
                });
            }

            var notifiedCounterIds = await ItemAreaLockSupport.EmitAsync(
                db, true, item, affectedPairs, staffId, now, request.Note, ct);

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Menu, $"ItemAreaLock.Lock(id={item.Id})", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"ItemAreaLock.Lock(id={item.Id})", ct);
            await versionService.BumpAsync(VersionScopes.Kitchen, $"ItemAreaLock.Lock(id={item.Id})", ct);

            var primaryAffectedAreaIds = affectedPairs
                .Where(p => p.ItemId == item.Id).Select(p => p.AreaId).ToList();
            var lockedSetMenuItemIds = affectedPairs
                .Select(p => p.ItemId).Where(id => id != item.Id).Distinct().ToList();

            return Result.Success(new Response(
                item.Id, primaryAffectedAreaIds, lockedSetMenuItemIds, notifiedCounterIds));
        }
    }
}
