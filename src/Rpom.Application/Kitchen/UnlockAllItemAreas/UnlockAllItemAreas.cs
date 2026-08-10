using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;

namespace Rpom.Application.Kitchen.UnlockAllItemAreas;

/// <summary>
///     Bếp mở lại "còn hàng" HÀNG LOẠT: gỡ mọi khoá F5 thủ công (<see cref="ItemAreaLock"/> IsIngredientLock=false)
///     của các món thuộc kitchen station hiện tại, trên TẤT CẢ area. Món còn nguyên liệu (BOM material) đang
///     khoá bởi <see cref="IngredientLock"/> thì BỎ QUA (trả về danh sách skip) — phải mở nguyên liệu trước.
///     Set menu (KitchenStationId = null) không nằm trong phạm vi. KHÁC unlock từng món: KHÔNG bắn
///     StaffNotification tới Cashier/Order Staff. Quyền <c>item:toggle_availability</c>.
/// </summary>
public static class UnlockAllItemAreas
{
    public sealed record Command(string? Note) : ICommand<Response>;

    public sealed record Response(
        IReadOnlyList<int> UnlockedItemIds,
        int UnlockedLockCount,
        IReadOnlyList<SkippedItem> Skipped);   // món bị bỏ qua vì còn nguyên liệu đang khoá

    public sealed record SkippedItem(int ItemId, string ItemName, IReadOnlyList<LockedMaterial> LockedMaterials);

    public sealed record LockedMaterial(int MaterialItemId, string Name);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator() => RuleFor(x => x.Note).MaximumLength(200);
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

            // F5 manual locks of this station's normal items (set menus have KitchenStationId = null → excluded).
            List<ItemAreaLock> candidateLocks = await db.ItemAreaLocks
                .Where(l => !l.IsIngredientLock && l.Item.KitchenStationId == station)
                .ToListAsync(ct);

            var itemIds = candidateLocks.Select(l => l.ItemId).Distinct().ToList();

            // Items still blocked by a locked ingredient (BOM material with an IngredientLock) → keep locked.
            var blocking = itemIds.Count == 0
                ? []
                : await db.BomLines
                    .Where(bl => itemIds.Contains(bl.SellableItemId) && bl.IsActive
                                 && db.IngredientLocks.Any(il => il.ItemId == bl.MaterialItemId))
                    .Select(bl => new { bl.SellableItemId, bl.MaterialItemId, MaterialName = bl.MaterialItem.Name })
                    .Distinct()
                    .ToListAsync(ct);
            var blockedItemIds = blocking.Select(b => b.SellableItemId).ToHashSet();

            List<ItemAreaLock> toRemove = candidateLocks
                .Where(l => !blockedItemIds.Contains(l.ItemId))
                .ToList();

            var skippedNames = blockedItemIds.Count == 0
                ? new Dictionary<int, string>()
                : (await db.Items.Where(i => blockedItemIds.Contains(i.Id))
                        .Select(i => new { i.Id, i.Name }).ToListAsync(ct))
                    .ToDictionary(i => i.Id, i => i.Name);
            List<SkippedItem> skipped = blocking
                .GroupBy(b => b.SellableItemId)
                .Select(g => new SkippedItem(
                    g.Key,
                    skippedNames.GetValueOrDefault(g.Key, ""),
                    g.Select(x => new LockedMaterial(x.MaterialItemId, x.MaterialName)).ToList()))
                .ToList();

            var unlockedItemIds = toRemove.Select(l => l.ItemId).Distinct().ToList();

            if (toRemove.Count == 0)
            {
                // Nothing to unlock (idempotent) — no mutation, no audit/bump.
                return Result.Success(new Response(unlockedItemIds, 0, skipped));
            }

            db.ItemAreaLocks.RemoveRange(toRemove);

            DateTime now = clock.UtcNow;
            int staffId = currentStaff.StaffAccountId;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);

            // Audit only — NO StaffNotification (do not alert Cashier/Order Staff for this bulk unlock).
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Item),
                EntityId = 0,
                Action = "ITEM_UNLOCK_ALL",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Mở khoá hàng loạt (station {station}): {toRemove.Count} dòng / {unlockedItemIds.Count} món"
                          + (skipped.Count > 0 ? $" | bỏ qua {skipped.Count} món kẹt nguyên liệu" : "")
                          + (string.IsNullOrWhiteSpace(request.Note) ? "" : $" | {request.Note.Trim()}"),
            });

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Menu, $"ItemAreaLock.UnlockAll(station={station})", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"ItemAreaLock.UnlockAll(station={station})", ct);
            await versionService.BumpAsync(VersionScopes.Kitchen, $"ItemAreaLock.UnlockAll(id={station})", ct);

            return Result.Success(new Response(unlockedItemIds, toRemove.Count, skipped));
        }
    }
}
