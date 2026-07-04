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
        IReadOnlyList<int> AffectedAreaIds,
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

            // Chỉ gỡ khoá F5 thủ công; dòng khoá do cascade nguyên liệu (IsIngredientLock) chỉ được gỡ
            // khi mở nguyên liệu (UnlockIngredient) — tránh F5 vô tình mở món đang thiếu nguyên liệu.
            var existing = await db.ItemAreaLocks
                .Where(l => l.ItemId == item.Id && targetAreaIds.Contains(l.AreaId) && !l.IsIngredientLock)
                .ToListAsync(ct);

            var affectedPairs = existing.Select(l => (l.ItemId, l.AreaId)).ToList();
            if (affectedPairs.Count == 0)
                return Result.Success(new Response(item.Id, [], []));

            db.ItemAreaLocks.RemoveRange(existing);

            var notifiedCounterIds = await ItemAreaLockSupport.EmitAsync(
                db, false, item, affectedPairs, staffId, now, request.Note, ct);

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Menu, $"ItemAreaLock.Unlock(id={item.Id})", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"ItemAreaLock.Unlock(id={item.Id})", ct);

            var affectedAreaIds = affectedPairs.Select(p => p.AreaId).Distinct().ToList();
            return Result.Success(new Response(item.Id, affectedAreaIds, notifiedCounterIds));
        }
    }
}
