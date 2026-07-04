using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.Kitchen.ProcessReturnItem;

/// <summary>
///     Bếp xử lý một dòng TRẢ HÀNG (refund OrderItem, Quantity âm) thuộc khu bếp của mình, kèm hoàn kho
///     <b>tuỳ chọn theo từng nguyên liệu</b>.
///     <list type="bullet">
///         <item><b>Món thường</b>: <c>RestockFull=true</c> → BE tự hoàn theo BOM × số lượng (món công thức
///             trả nguyên liệu, hàng stockable trả chính nó). <c>false</c> → FE gửi
///             <see cref="Command.Ingredients"/> (item + số lượng cụ thể, mỗi loại ≤ định mức BOM). Danh
///             sách rỗng = không hoàn kho (đồ đã nấu, không thu hồi).</item>
///         <item><b>Set menu/combo</b>: hoàn theo từng <see cref="Command.Components"/> (refund
///             OrderItemDetail). Một lần gọi phải gửi ĐẦY ĐỦ các component thuộc khu bếp đang xử lý. Set chỉ
///             chuyển DONE khi MỌI component kitchen-routed (kể cả khác station) đã được hoàn.</item>
///     </list>
///     Tiền đã giảm khi dòng refund được gửi bếp (recompute) — bước này không đụng tiền. Quyền
///     <c>order_item:process_return</c>.
/// </summary>
public static class ProcessReturnItem
{
    public sealed record Command(
        long OrderItemId,
        bool RestockFull,
        string? Note,
        IReadOnlyList<IngredientReturn> Ingredients,
        IReadOnlyList<ComponentReturn> Components) : ICommand<Response>;

    /// <summary>One ingredient/stockable item + quantity (in that item's base UoM) to restock.</summary>
    public sealed record IngredientReturn(int ItemId, decimal Quantity);

    /// <summary>One set-menu refund component to process for the current station.</summary>
    public sealed record ComponentReturn(
        int OrderItemDetailId, bool RestockFull, IReadOnlyList<IngredientReturn> Ingredients);

    public sealed record Response(
        long OrderItemId,
        string Status,
        bool IsSetMenu,
        int ProcessedComponents,
        int RemainingComponents);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.OrderItemId).GreaterThan(0);
            RuleFor(x => x.Note).MaximumLength(500);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IStockMovementService stockMovement,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        private static readonly string[] Actionable =
            [OrderItemStatus.Pending, OrderItemStatus.Processing, OrderItemStatus.Ready];

        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            int? stationId = currentStaff.KitchenStationId;
            if (stationId is null) return Result.Failure<Response>(KitchenStationErrors.NotSelected);
            int station = stationId.Value;

            OrderItem? refund = await db.OrderItems
                .FirstOrDefaultAsync(oi => oi.Id == request.OrderItemId, ct);
            if (refund is null) return Result.Failure<Response>(OrderItemErrors.NotFound);

            if (refund.Quantity >= 0 || refund.OriginalOrderItemId is null)
                return Result.Failure<Response>(OrderItemErrors.NotReturnLine);

            string ticketStatus = await db.Tickets
                .Where(t => t.Id == refund.TicketId).Select(t => t.Status).FirstAsync(ct);
            if (ticketStatus != TicketStatus.Open)
                return Result.Failure<Response>(TicketErrors.NotOpen);

            bool isSet = await db.Items.AnyAsync(i => i.Id == refund.ItemId && i.SetMenu != null, ct);

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            return isSet
                ? await HandleSetAsync(request, refund, station, staffId, now, ct)
                : await HandleSingleAsync(request, refund, station, staffId, now, ct);
        }

        private async Task<Result<Response>> HandleSingleAsync(
            Command request, OrderItem refund, int station, int staffId, DateTime now, CancellationToken ct)
        {
            if (request.Components.Count > 0)
                return Result.Failure<Response>(OrderItemErrors.ReturnNotSetMenu);
            if (refund.KitchenStationId != station)
                return Result.Failure<Response>(OrderItemErrors.WrongStation);
            if (!Actionable.Contains(refund.Status))
                return Result.Failure<Response>(OrderItemErrors.ReturnNotActionable);

            var caps = await stockMovement.GetReturnBreakdownAsync(refund.Id, ct);
            var (err, lines) = BuildLines(request.RestockFull, request.Ingredients, caps);
            if (err is not null) return Result.Failure<Response>(err);

            refund.Status = OrderItemStatus.Done;
            refund.DoneAt = now;
            refund.UpdatedAt = now;
            if (!string.IsNullOrWhiteSpace(request.Note))
                refund.CancellationNote = request.Note.Trim();

            await RollupOrdersAsync(refund.TicketId, now, ct);
            await AddAuditAsync(refund.Id, $"Bếp xử lý trả hàng món {refund.ItemCode} x{-refund.Quantity}", request.Note, staffId, now, ct);
            await db.SaveChangesAsync(ct);

            await stockMovement.RestockReturnLinesAsync(refund.Id, lines, staffId, ct);

            await BumpAsync(station, refund.Id, ct);
            return Result.Success(new Response(refund.Id, refund.Status, false, 0, 0));
        }

        private async Task<Result<Response>> HandleSetAsync(
            Command request, OrderItem refund, int station, int staffId, DateTime now, CancellationToken ct)
        {
            var components = await db.OrderItemDetails
                .Where(d => d.OrderItemId == refund.Id)
                .ToListAsync(ct);

            var stationActionable = components
                .Where(d => d.KitchenStationId == station && Actionable.Contains(d.Status))
                .ToList();
            if (stationActionable.Count == 0)
                return Result.Failure<Response>(OrderItemErrors.ReturnNotActionable);

            // Một lần xử lý phải gửi ĐẦY ĐỦ các component đang chờ của khu bếp này.
            var requestedIds = request.Components.Select(c => c.OrderItemDetailId).ToHashSet();
            var stationIds = stationActionable.Select(d => d.Id).ToHashSet();
            if (!requestedIds.SetEquals(stationIds))
                return Result.Failure<Response>(OrderItemErrors.ReturnComponentsIncomplete);

            // Validate + build restock plan trước khi mutate.
            var plan = new List<(int DetailId, IReadOnlyList<ReturnIngredient> Lines)>();
            foreach (var c in request.Components)
            {
                var caps = await stockMovement.GetComponentReturnBreakdownAsync(c.OrderItemDetailId, ct);
                var (err, lines) = BuildLines(c.RestockFull, c.Ingredients, caps);
                if (err is not null) return Result.Failure<Response>(err);
                plan.Add((c.OrderItemDetailId, lines));
            }

            foreach (var d in stationActionable)
            {
                d.Status = OrderItemStatus.Done;
                d.DoneAt = now;
                d.UpdatedAt = now;
            }

            // Set chỉ DONE khi mọi component kitchen-routed (kể cả khác station) đã Done.
            var kitchenComps = components.Where(d => d.KitchenStationId != null).ToList();
            int processed = kitchenComps.Count(d => d.Status == OrderItemStatus.Done);
            int remaining = kitchenComps.Count - processed;

            if (remaining == 0)
            {
                refund.Status = OrderItemStatus.Done;
                refund.DoneAt = now;
                await RollupOrdersAsync(refund.TicketId, now, ct);
            }
            else
            {
                refund.Status = OrderItemStatus.Processing;
            }
            refund.UpdatedAt = now;
            if (!string.IsNullOrWhiteSpace(request.Note))
                refund.CancellationNote = request.Note.Trim();

            await AddAuditAsync(refund.Id,
                $"Bếp xử lý trả hàng set {refund.ItemCode}: {stationActionable.Count} component (còn {remaining})",
                request.Note, staffId, now, ct);
            await db.SaveChangesAsync(ct);

            foreach (var (detailId, lines) in plan)
                await stockMovement.RestockReturnComponentLinesAsync(detailId, lines, staffId, ct);

            await BumpAsync(station, refund.Id, ct);
            return Result.Success(new Response(refund.Id, refund.Status, true, processed, remaining));
        }

        /// <summary>
        ///     Full → use the BOM-derived caps as-is. Partial → aggregate the requested ingredients by item,
        ///     reject unknown items (<see cref="OrderItemErrors.ReturnIngredientInvalid"/>), non-positive
        ///     quantities, and any item exceeding its BOM cap (<see cref="OrderItemErrors.ReturnQuantityExceedsBom"/>).
        /// </summary>
        private static (Error?, IReadOnlyList<ReturnIngredient>) BuildLines(
            bool restockFull, IReadOnlyList<IngredientReturn> requested, IReadOnlyList<ReturnIngredient> caps)
        {
            if (restockFull) return (null, caps);

            var capById = caps.ToDictionary(c => c.ItemId, c => c.BaseQty);
            var result = new List<ReturnIngredient>();
            foreach (var g in requested.GroupBy(r => r.ItemId))
            {
                decimal qty = g.Sum(r => r.Quantity);
                if (qty <= 0) return (OrderItemErrors.ReturnQuantityInvalid, []);
                if (!capById.TryGetValue(g.Key, out var cap))
                    return (OrderItemErrors.ReturnIngredientInvalid, []);
                if (qty > cap) return (OrderItemErrors.ReturnQuantityExceedsBom, []);
                result.Add(new ReturnIngredient(g.Key, qty));
            }
            return (null, result);
        }

        private async Task RollupOrdersAsync(long ticketId, DateTime now, CancellationToken ct)
        {
            // Load TRACKED so the just-set refund.Status (not yet saved) is reflected via identity resolution.
            var allItems = await db.OrderItems
                .Where(oi => oi.TicketId == ticketId)
                .ToListAsync(ct);
            bool allTerminal = allItems.All(x =>
                x.Status == OrderItemStatus.Done || x.Status == OrderItemStatus.Cancelled);
            if (!allTerminal) return;

            var orderIds = allItems.Select(x => x.OrderId).Distinct().ToList();
            var orders = await db.Orders.Where(o => orderIds.Contains(o.Id)).ToListAsync(ct);
            foreach (var o in orders.Where(o => o.Status != OrderStatus.Done && o.Status != OrderStatus.Deleted))
            {
                o.Status = OrderStatus.Done;
                o.UpdatedAt = now;
            }
        }

        private async Task AddAuditAsync(long refundId, string summary, string? note, int staffId, DateTime now, CancellationToken ct)
        {
            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(OrderItem),
                EntityId = refundId,
                Action = "RETURN_PROCESS",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = summary + (string.IsNullOrWhiteSpace(note) ? "" : $" | {note.Trim()}")
            });
        }

        private async Task BumpAsync(int station, long refundId, CancellationToken ct)
        {
            await versionService.BumpAsync(VersionScopes.Kitchen, $"Return.Process(orderItemId={refundId})", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"Return.Process(orderItemId={refundId})", ct);
        }
    }
}
