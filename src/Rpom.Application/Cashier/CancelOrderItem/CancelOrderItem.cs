using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.CancelOrderItem;

/// <summary>
///     Order staff cancels one or more pending order items. PENDING → CANCELLED.
///     Only cancellable from PENDING — once kitchen has started, use Refund instead.
///     Each line may optionally specify a Quantity to cancel only a portion of the
///     item's ordered quantity (partial cancel). When Quantity is null or covers the full
///     remaining qty, the entire line is cancelled. For partial cancel a shadow row with
///     status CANCELLED records the cancelled portion and the original line is reduced.
///     If all items are terminal, parent orders → DONE.
/// </summary>
public static class CancelOrderItem
{
    public sealed record CancelLine(long OrderItemId, decimal? Quantity = null);

    // One cancellation reason applies to the whole batch (FR-OS-07) — recorded on every
    // cancelled row and on any partial-cancel shadow row.
    public sealed record Command(
        long TicketId, int CancellationReasonId, IReadOnlyList<CancelLine> Lines) : ICommand<Response>;
    public sealed record Response(int UpdatedCount, string NewStatus);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.TicketId).GreaterThan(0);
            RuleFor(x => x.CancellationReasonId).GreaterThan(0);
            RuleFor(x => x.Lines).NotEmpty();
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard guard,
        ITicketRecomputeService ticketRecompute,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var ticket = await db.Tickets
                .Where(t => t.Id == request.TicketId)
                .Select(t => new { t.Id, t.TableId, t.Status })
                .FirstOrDefaultAsync(ct);
            if (ticket is null) return Result.Failure<Response>(TicketErrors.NotFound);
            if (ticket.Status != TicketStatus.Open) return Result.Failure<Response>(TicketErrors.NotOpen);

            int staffId = currentStaff.StaffAccountId;
            Result held = await guard.EnsureHeldAsync(ticket.TableId, staffId, ct);
            if (held.IsFailure) return Result.Failure<Response>(held.Error);

            // Reason must exist and still be active — a cancel must record why (FR-OS-07).
            bool reasonOk = await db.CancellationReasons
                .AnyAsync(r => r.Id == request.CancellationReasonId && r.IsActive, ct);
            if (!reasonOk) return Result.Failure<Response>(OrderItemErrors.InvalidCancellationReason);

            var ids = request.Lines.Select(l => l.OrderItemId).Distinct().ToList();
            var items = await db.OrderItems
                .Where(oi => ids.Contains(oi.Id) && oi.TicketId == request.TicketId)
                .ToListAsync(ct);

            if (items.Count != ids.Count) return Result.Failure<Response>(OrderItemErrors.WrongTicket);
            if (items.Any(oi => oi.Status != OrderItemStatus.Pending))
                return Result.Failure<Response>(OrderItemErrors.NotPending);

            var qtyByItem = request.Lines.DistinctBy(l => l.OrderItemId)
                .ToDictionary(l => l.OrderItemId, l => l.Quantity);

            DateTime now = clock.UtcNow;
            int updatedCount = 0;
            var fullyCancelledIds = new List<long>();

            foreach (var oi in items)
            {
                decimal cancelQty = qtyByItem.GetValueOrDefault(oi.Id) ?? 0m;
                if (cancelQty <= 0m || cancelQty >= oi.Quantity)
                {
                    // Full-line cancel: mark the whole row CANCELLED.
                    oi.Status = OrderItemStatus.Cancelled;
                    oi.CancelledAt = now;
                    oi.CancellationReasonId = request.CancellationReasonId;
                    oi.CancelledByStaffId = staffId;
                    oi.UpdatedAt = now;
                    fullyCancelledIds.Add(oi.Id);
                    updatedCount++;
                }
                else
                {
                    // Partial cancel: reduce the original and create a shadow CANCELLED row.
                    oi.Quantity -= cancelQty;
                    oi.UpdatedAt = now;
                    db.OrderItems.Add(new OrderItem
                    {
                        OrderId = oi.OrderId,
                        TicketId = oi.TicketId,
                        ItemId = oi.ItemId,
                        ItemCode = oi.ItemCode,
                        ItemName = oi.ItemName,
                        UomId = oi.UomId,
                        UomCode = oi.UomCode,
                        UomName = oi.UomName,
                        Quantity = cancelQty,
                        UnitPrice = oi.UnitPrice,
                        ChoicePricePerUnit = oi.ChoicePricePerUnit,
                        VatPercent = oi.VatPercent,
                        ServiceChargePercent = oi.ServiceChargePercent,
                        ServiceChargeVatPercent = oi.ServiceChargeVatPercent,
                        KitchenStationId = oi.KitchenStationId,
                        Status = OrderItemStatus.Cancelled,
                        CancelledAt = now,
                        CancellationReasonId = request.CancellationReasonId,
                        CancelledByStaffId = staffId,
                        OriginalOrderItemId = oi.Id,
                        SentAt = oi.SentAt,
                        Notes = oi.Notes,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                    updatedCount++;
                }
            }

            // Huỷ nguyên 1 set parent ==> huỷ luôn các order item detail (rời KDS).
            if (fullyCancelledIds.Count > 0)
            {
                var comps = await db.OrderItemDetails
                    .Where(d => fullyCancelledIds.Contains(d.OrderItemId)
                                && d.KitchenStationId != null
                                && d.Status != OrderItemStatus.Cancelled
                                && d.Status != OrderItemStatus.Done)
                    .ToListAsync(ct);
                foreach (var d in comps)
                {
                    d.Status = OrderItemStatus.Cancelled;
                    d.UpdatedAt = now;
                }
            }

            // Persist cancellations FIRST: the rollup below reads order-item status via a
            // projection (server-side SQL), which does not see unsaved tracked changes.
            await db.SaveChangesAsync(ct);

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);
            var cancelledNames = items.Select(oi => $"{oi.ItemName} (qty={qtyByItem.GetValueOrDefault(oi.Id) ?? oi.Quantity})").ToList();
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticket.Id,
                Action = "CANCEL_ITEM",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Cancelled {updatedCount} item(s): {string.Join(", ", cancelledNames)}"
            });
            await db.SaveChangesAsync(ct);

            // Per affected order: if all its own items are terminal, roll the order up to DONE.
            await OrderRollup.BumpFullyTerminalOrdersAsync(
                db, items.Select(oi => oi.OrderId).Distinct().ToList(), now, ct);

            await db.SaveChangesAsync(ct);
            await ticketRecompute.RecomputeAsync(ticket.Id, ct);
            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Kitchen, $"CancelItem(ticketId={ticket.Id})", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"CancelItem(ticketId={ticket.Id})", ct);

            return Result.Success(new Response(updatedCount, OrderItemStatus.Cancelled));
        }
    }
}
