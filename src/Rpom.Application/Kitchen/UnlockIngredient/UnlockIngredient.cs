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

namespace Rpom.Application.Kitchen.UnlockIngredient;

/// <summary>
///     Mở lại một NGUYÊN LIỆU → DELETE <see cref="Rpom.Domain.Operations.IngredientLock"/>. Gỡ khoá lây các
///     món HasRecipe dùng nó, NHƯNG chỉ những món không còn nguyên liệu nào khác đang khoá; chỉ gỡ dòng
///     <see cref="Rpom.Domain.Operations.ItemAreaLock"/> do cascade (IsIngredientLock=true), không đụng khoá
///     F5 thủ công. Quyền <c>item:toggle_availability</c>.
/// </summary>
public static class UnlockIngredient
{
    public sealed record Command(int ItemId) : ICommand<Response>;

    public sealed record Response(
        int ItemId,
        bool Locked,
        IReadOnlyList<int> UnlockedRecipeItemIds);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator() => RuleFor(x => x.ItemId).GreaterThan(0);
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var lockRow = await db.IngredientLocks
                .FirstOrDefaultAsync(l => l.ItemId == request.ItemId, ct);
            if (lockRow is null)
                return Result.Success(new Response(request.ItemId, false, [])); // đã mở sẵn

            db.IngredientLocks.Remove(lockRow);

            // Các món HasRecipe từng dùng nguyên liệu này.
            var recipeItemIds = await db.BomLines
                .Where(bl => bl.MaterialItemId == request.ItemId && bl.IsActive)
                .Select(bl => bl.SellableItemId)
                .Distinct()
                .ToListAsync(ct);

            // Nguyên liệu còn đang khoá (trừ cái đang mở).
            var stillLockedMaterials = await db.IngredientLocks
                .Where(l => l.ItemId != request.ItemId)
                .Select(l => l.ItemId)
                .ToListAsync(ct);

            // Món vẫn bị chặn bởi 1 nguyên liệu khác đang khoá → giữ nguyên.
            var stillBlocked = stillLockedMaterials.Count == 0
                ? []
                : (await db.BomLines
                    .Where(bl => recipeItemIds.Contains(bl.SellableItemId) && bl.IsActive
                                 && stillLockedMaterials.Contains(bl.MaterialItemId))
                    .Select(bl => bl.SellableItemId)
                    .Distinct()
                    .ToListAsync(ct)).ToHashSet();

            var freeable = recipeItemIds.Where(id => !stillBlocked.Contains(id)).ToList();

            DateTime now = clock.UtcNow;
            int staffId = currentStaff.StaffAccountId;

            // Chỉ gỡ dòng khoá do cascade nguyên liệu; giữ khoá F5 thủ công. freedPairs = dòng vừa xoá →
            // món còn hàng trở lại ở area đó (area này chắc chắn không bị F5 vì single-flag). KHÔNG đụng set menu.
            var toRemove = await db.ItemAreaLocks
                .Where(l => freeable.Contains(l.ItemId) && l.IsIngredientLock)
                .ToListAsync(ct);
            var freedPairs = toRemove.Select(l => (l.ItemId, l.AreaId)).ToList();
            db.ItemAreaLocks.RemoveRange(toRemove);

            // Notify Available cho các cặp vừa còn hàng — giữ nguyên format.
            await ItemAreaLockSupport.NotifyAsync(db, false, freedPairs, staffId, now, null, ct);

            var itemInfo = await db.Items.Where(i => i.Id == request.ItemId)
                .Select(i => new { i.Code, i.Name }).FirstAsync(ct);

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Item),
                EntityId = request.ItemId,
                Action = "INGREDIENT_UNLOCK",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Mở nguyên liệu {itemInfo.Code} | gỡ khoá món [{string.Join(",", freeable)}]",
            });

            // Broadcast tới toàn bộ kitchen station — nguyên liệu vừa mở lại (chỉ tới đây khi có lock để gỡ).
            db.KitchenNotifications.Add(new KitchenNotification
            {
                Type = KitchenNotificationType.IngredientUnlock,
                Title = "Nguyên liệu còn hàng",
                Body = $"Nguyên liệu {itemInfo.Name} đã có hàng trở lại — mở khoá toàn bếp.",
                RefItemId = request.ItemId,
                CreatedByKitchenStationId = currentStaff.KitchenStationId,
                CreatedByStaffId = staffId,
                CreatedAt = now,
            });

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Menu, $"IngredientLock.Unlock(id={request.ItemId})", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"IngredientLock.Unlock(id={request.ItemId})", ct);
            await versionService.BumpAsync(VersionScopes.Kitchen, $"IngredientLock.Unlock(id={request.ItemId})", ct);

            return Result.Success(new Response(request.ItemId, false, freeable));
        }
    }
}
