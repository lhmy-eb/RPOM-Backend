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

namespace Rpom.Application.Kitchen.LockIngredient;

/// <summary>
///     Khoá "hết hàng" một NGUYÊN LIỆU toàn hệ thống → INSERT <see cref="IngredientLock"/>. Cascade: mọi món
///     HasRecipe dùng nguyên liệu này (qua BomLine active) bị khoá lây ở TẤT CẢ area phục vụ bằng dòng
///     <see cref="ItemAreaLock"/> (IsIngredientLock=true) — nhờ đó luồng order/menu chặn tự động.
///     Không theo Area/Station. Quyền <c>item:toggle_availability</c>.
/// </summary>
public static class LockIngredient
{
    public sealed record Command(int ItemId, string? Note) : ICommand<Response>;

    public sealed record Response(
        int ItemId,
        bool Locked,
        IReadOnlyList<int> LockedRecipeItemIds);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.ItemId).GreaterThan(0);
            RuleFor(x => x.Note).MaximumLength(200);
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
            var item = await db.Items
                .Where(i => i.Id == request.ItemId)
                .Select(i => new { i.Id, i.Code, i.Name })
                .FirstOrDefaultAsync(ct);
            if (item is null) return Result.Failure<Response>(ItemErrors.NotFound);

            // Nguyên liệu = được dùng làm material trong BomLine active.
            bool isMaterial = await db.BomLines
                .AnyAsync(bl => bl.MaterialItemId == item.Id && bl.IsActive, ct);
            if (!isMaterial) return Result.Failure<Response>(ItemErrors.NotAnIngredient);

            DateTime now = clock.UtcNow;
            int staffId = currentStaff.StaffAccountId;
            string? note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();

            bool already = await db.IngredientLocks.AnyAsync(l => l.ItemId == item.Id, ct);
            if (!already)
            {
                db.IngredientLocks.Add(new IngredientLock
                {
                    ItemId = item.Id,
                    LockedByStaffId = staffId,
                    Note = note,
                    LockedAt = now,
                });
            }

            // Cascade: các món HasRecipe dùng nguyên liệu này.
            var recipeItemIds = await db.BomLines
                .Where(bl => bl.MaterialItemId == item.Id && bl.IsActive)
                .Select(bl => bl.SellableItemId)
                .Distinct()
                .ToListAsync(ct);

            var serving = await ItemAreaLockSupport.ServingAreasAsync(db, recipeItemIds, ct);

            // wanted = (recipe item, All serving area). Dùng làm inflight cho cascade set menu (check MODIFIER).
            var wanted = new HashSet<(int ItemId, int AreaId)>();
            foreach (int rId in recipeItemIds)
                foreach (int a in serving.GetValueOrDefault(rId) ?? [])
                    wanted.Add((rId, a));

            // Mặc định lock cả set menu chứa các recipe item (COMPONENT auto; MODIFIER khi mọi option đã khoá).
            await ItemAreaLockSupport.AddContainingSetMenuLocksAsync(db, wanted.ToList(), wanted, ct);

            // Bỏ qua cặp đã có dòng khoá (dù nguồn nào) → không tạo lại, không notify lại.
            var wantedItemIds = wanted.Select(p => p.ItemId).Distinct().ToList();
            var existing = (await db.ItemAreaLocks
                    .Where(l => wantedItemIds.Contains(l.ItemId))
                    .Select(l => new { l.ItemId, l.AreaId })
                    .ToListAsync(ct))
                .Select(l => (l.ItemId, l.AreaId)).ToHashSet();
            var newPairs = wanted.Where(p => !existing.Contains(p)).ToList();

            // Không đổi gì (đã khoá sẵn + không có dòng mới) → no-op.
            if (already && newPairs.Count == 0)
                return Result.Success(new Response(item.Id, true, []));

            foreach (var (itemId, areaId) in newPairs)
            {
                db.ItemAreaLocks.Add(new ItemAreaLock
                {
                    ItemId = itemId,
                    AreaId = areaId,
                    LockedByStaffId = staffId,
                    Note = note,
                    LockedAt = now,
                    IsIngredientLock = true,
                    AppliesToSetMenu = true, // hết nguyên liệu = hết thật → chặn cả trong set menu
                });
            }

            var affectedItemIds = newPairs.Select(p => p.ItemId).Distinct().ToList();

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Item),
                EntityId = item.Id,
                Action = "INGREDIENT_LOCK",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Khoá nguyên liệu {item.Code} | ảnh hưởng [{string.Join(",", affectedItemIds)}]"
                          + (note is null ? "" : $" | {note}"),
            });

            // Notify Out-of-Stock cho các cặp (món/set menu, area) mới khoá — giữ nguyên format.
            await ItemAreaLockSupport.NotifyAsync(db, true, newPairs, staffId, now, note, ct);

            // Broadcast tới toàn bộ kitchen station — chỉ khi nguyên liệu VỪA bị khoá (không phải đã khoá sẵn).
            if (!already)
            {
                db.KitchenNotifications.Add(new KitchenNotification
                {
                    Type = KitchenNotificationType.IngredientLock,
                    Title = "Nguyên liệu hết hàng",
                    Body = $"Nguyên liệu {item.Name} đã bị khoá (hết hàng) — áp dụng toàn bếp."
                           + (note is null ? "" : $" ({note})"),
                    RefItemId = item.Id,
                    CreatedByKitchenStationId = currentStaff.KitchenStationId,
                    CreatedByStaffId = staffId,
                    CreatedAt = now,
                });
            }

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Menu, $"IngredientLock.Lock(id={item.Id})", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"IngredientLock.Lock(id={item.Id})", ct);
            await versionService.BumpAsync(VersionScopes.Kitchen, $"IngredientLock.Lock(id={item.Id})", ct);

            return Result.Success(new Response(item.Id, true, affectedItemIds));
        }
    }
}
