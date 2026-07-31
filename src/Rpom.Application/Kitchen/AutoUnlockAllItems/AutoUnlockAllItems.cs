using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;

namespace Rpom.Application.Kitchen.AutoUnlockAllItems;

/// <summary>
///     Day-rollover auto-reset (system job): if Owner/Admin bật <c>kitchen.auto_unlock_all_on_new_day</c>,
///     gỡ TẤT CẢ khoá món (<see cref="Rpom.Domain.Operations.ItemAreaLock" />) trên mọi khu — cả khoá F5 lẫn
///     khoá cascade nguyên liệu, KHÔNG quan tâm nguyên liệu còn khoá hay không. GIỮ nguyên các dòng
///     <see cref="Rpom.Domain.Operations.IngredientLock" /> (chỉ reset khoá cấp món). KHÔNG bắn StaffNotification
///     tới Cashier/Order Staff. Idempotent — không có khoá nào thì no-op.
/// </summary>
public static class AutoUnlockAllItems
{
    public sealed record Command : ICommand<Response>;

    public sealed record Response(bool Enabled, int RemovedLockCount);

    internal sealed class Handler(
        IDbContext db,
        IConfigValueService config,
        IDateTimeProvider clock,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            if (!await config.GetBoolAsync(ConfigCodes.KitchenAutoUnlockAllOnNewDay, false, ct))
            {
                return Result.Success(new Response(false, 0));
            }

            // Gỡ mọi khoá cấp món (F5 + cascade nguyên liệu). Không đụng IngredientLocks.
            var locks = await db.ItemAreaLocks.ToListAsync(ct);
            if (locks.Count == 0)
            {
                return Result.Success(new Response(true, 0));
            }

            db.ItemAreaLocks.RemoveRange(locks);

            // Ghi 1 AuditLog SYSTEM (không có staff actor); KHÔNG bắn StaffNotification.
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Item),
                EntityId = 0,
                Action = "ITEM_UNLOCK_ALL_AUTO",
                ActorStaffAccountId = null,
                ActorFullName = "SYSTEM",
                Timestamp = clock.UtcNow,
                Summary = $"Tự động gỡ tất cả khoá món đầu ngày: {locks.Count} dòng (không quan tâm nguyên liệu)"
            });

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Menu, "ItemAreaLock.AutoUnlockAll", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, "ItemAreaLock.AutoUnlockAll", ct);

            return Result.Success(new Response(true, locks.Count));
        }
    }
}
