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

            DateTime now = clock.UtcNow;
            int staffId = currentStaff.StaffAccountId;

            var wanted = new HashSet<(int ItemId, int AreaId)>();
            foreach (int a in targetAreaIds) wanted.Add((item.Id, a));

            if (request.LockContainingSetMenus)
                await AddContainingSetMenuLocksAsync(item.Id, targetAreaIds, wanted, ct);

            var wantedItemIds = wanted.Select(p => p.ItemId).Distinct().ToList();
            var existing = (await db.ItemAreaLocks
                    .Where(l => wantedItemIds.Contains(l.ItemId) && targetAreaIds.Contains(l.AreaId))
                    .Select(l => new { l.ItemId, l.AreaId })
                    .ToListAsync(ct))
                .Select(l => (l.ItemId, l.AreaId)).ToHashSet();

            var affectedPairs = wanted.Where(p => !existing.Contains(p)).ToList();
            if (affectedPairs.Count == 0)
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
                });
            }

            var notifiedCounterIds = await ItemAreaLockSupport.EmitAsync(
                db, true, item, affectedPairs, staffId, now, request.Note, ct);

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Menu, $"ItemAreaLock.Lock(id={item.Id})", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"ItemAreaLock.Lock(id={item.Id})", ct);

            var primaryAffectedAreaIds = affectedPairs
                .Where(p => p.ItemId == item.Id).Select(p => p.AreaId).ToList();
            var lockedSetMenuItemIds = affectedPairs
                .Select(p => p.ItemId).Where(id => id != item.Id).Distinct().ToList();

            return Result.Success(new Response(
                item.Id, primaryAffectedAreaIds, lockedSetMenuItemIds, notifiedCounterIds));
        }

        /// <summary>
        ///     Thêm cặp (setMenuItemId, areaId) cần khoá vào <paramref name="pairs"/> khi món
        ///     <paramref name="itemId"/> là COMPONENT hoặc MODIFIER trong set menu.
        /// </summary>
        private async Task AddContainingSetMenuLocksAsync(
            int itemId, List<int> targetAreaIds, HashSet<(int, int)> pairs, CancellationToken ct)
        {
            var componentSetMenuIds = await db.SetMenuDetails
                .Where(d => d.DetailType == SetMenuDetailType.Component && d.ComponentItemId == itemId)
                .Select(d => d.SetMenuItemId)
                .Distinct()
                .ToListAsync(ct);

            var choiceCategoryIds = await db.Modifiers
                .Where(m => m.ItemId == itemId)
                .Select(m => m.ChoiceCategoryId)
                .Distinct()
                .ToListAsync(ct);

            var ccSetMenuLinks = choiceCategoryIds.Count == 0
                ? []
                : await db.SetMenuDetails
                    .Where(d => d.DetailType == SetMenuDetailType.ChoiceCategory
                                && d.ChoiceCategoryId != null
                                && choiceCategoryIds.Contains(d.ChoiceCategoryId.Value))
                    .Select(d => new { d.SetMenuItemId, ChoiceCategoryId = d.ChoiceCategoryId!.Value })
                    .ToListAsync(ct);

            var allSetMenuIds = componentSetMenuIds
                .Concat(ccSetMenuLinks.Select(x => x.SetMenuItemId))
                .Distinct().ToList();
            if (allSetMenuIds.Count == 0) return;

            var serving = await ItemAreaLockSupport.ServingAreasAsync(db, allSetMenuIds, ct);

            // Case 1: component out → khoá set menu ở mọi area đích mà set menu phục vụ.
            foreach (int smId in componentSetMenuIds)
            {
                var smAreas = serving.GetValueOrDefault(smId) ?? [];
                foreach (int a in targetAreaIds)
                    if (smAreas.Contains(a)) pairs.Add((smId, a));
            }

            if (ccSetMenuLinks.Count == 0) return;

            // Case 2: per-area, khoá set menu nếu MỌI option của choice-category đã khoá tại area đó.
            var ccIds = ccSetMenuLinks.Select(x => x.ChoiceCategoryId).Distinct().ToList();
            var optionsByCc = (await db.Modifiers
                    .Where(m => ccIds.Contains(m.ChoiceCategoryId))
                    .Select(m => new { m.ChoiceCategoryId, m.ItemId })
                    .ToListAsync(ct))
                .GroupBy(x => x.ChoiceCategoryId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ItemId).Distinct().ToList());

            var allOptionItemIds = optionsByCc.Values.SelectMany(x => x).Distinct().ToList();
            var optionLocks = (await db.ItemAreaLocks
                    .Where(l => allOptionItemIds.Contains(l.ItemId) && targetAreaIds.Contains(l.AreaId))
                    .Select(l => new { l.ItemId, l.AreaId })
                    .ToListAsync(ct))
                .Select(l => (l.ItemId, l.AreaId)).ToHashSet();
            // Món đang khoá → coi như đã khoá ở mọi area đích (locks chưa INSERT tại thời điểm check).
            foreach (int a in targetAreaIds) optionLocks.Add((itemId, a));

            foreach (var link in ccSetMenuLinks)
            {
                var options = optionsByCc.GetValueOrDefault(link.ChoiceCategoryId) ?? [];
                if (options.Count == 0) continue;
                var smAreas = serving.GetValueOrDefault(link.SetMenuItemId) ?? [];
                foreach (int a in targetAreaIds)
                {
                    if (!smAreas.Contains(a)) continue;
                    if (options.All(optId => optionLocks.Contains((optId, a))))
                        pairs.Add((link.SetMenuItemId, a));
                }
            }
        }
    }
}
