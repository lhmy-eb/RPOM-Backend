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

namespace Rpom.Application.Cashier.AddRefundLine;

/// <summary>
///     Add a refund (return) line for an order item that has already been served (DONE). If a draft
///     (not-yet-sent) refund line already exists for this original, the requested quantity is MERGED
///     into it — only Quantity accumulates, the existing line's reason/note from its first creation is
///     kept — instead of creating a second row. Otherwise creates a new negative-quantity DRAFT cart line
///     snapshotted from the original OrderItem and linked via OriginalOrderItemId. The cashier then sends
///     it through the normal SendOrder path. PENDING/PROCESSING/READY originals aren't refundable yet —
///     PENDING uses Cancel; PROCESSING/READY must reach DONE first. Total refunded (already-sent +
///     draft) across all rounds is capped at the original's quantity.
/// </summary>
public static class AddRefundLine
{
    public sealed record Command(
        long TicketId, long OrderItemId, decimal Quantity, int CancellationReasonId, string? CancellationNote)
        : ICommand<Response>;

    public sealed record Response(long CartItemId, long OrderId, decimal Quantity);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.TicketId).GreaterThan(0);
            RuleFor(x => x.OrderItemId).GreaterThan(0);
            RuleFor(x => x.Quantity).GreaterThan(0);
            RuleFor(x => x.CancellationReasonId).GreaterThan(0);
            RuleFor(x => x.CancellationNote).MaximumLength(500);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard guard,
        ICartRecomputeService cartRecompute,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var ticket = await db.Tickets
                .Where(t => t.Id == request.TicketId)
                .Select(t => new { t.Id, t.TableId, t.Status, t.SplitFromTicketId })
                .FirstOrDefaultAsync(ct);
            if (ticket is null) return Result.Failure<Response>(TicketErrors.NotFound);
            if (ticket.Status != TicketStatus.Open) return Result.Failure<Response>(TicketErrors.NotOpen);
            if (ticket.SplitFromTicketId is not null)
                return Result.Failure<Response>(TicketErrors.SplitTicketReadOnly);

            Result held = await guard.EnsureHeldAsync(ticket.TableId, currentStaff.StaffAccountId, ct);
            if (held.IsFailure) return Result.Failure<Response>(held.Error);

            OrderItem? original = await db.OrderItems
                .FirstOrDefaultAsync(o => o.Id == request.OrderItemId && o.TicketId == ticket.Id, ct);
            if (original is null) return Result.Failure<Response>(OrderItemErrors.WrongTicket);

            if (original.Quantity <= 0m || original.OriginalOrderItemId is not null)
                return Result.Failure<Response>(OrderItemErrors.CannotRefundRefund);

            if (original.Status != OrderItemStatus.Done)
                return Result.Failure<Response>(OrderItemErrors.NotRefundable);

            var reason = await db.CancellationReasons
                .Where(r => r.Id == request.CancellationReasonId)
                .Select(r => new { r.IsActive })
                .FirstOrDefaultAsync(ct);
            if (reason is null || !reason.IsActive)
                return Result.Failure<Response>(TicketErrors.InvalidCancellationReason);

            // Remaining = original qty minus everything already refunded, across BOTH already-sent
            // refund OrderItems and still-draft refund CartItems (all carry negative quantities).
            decimal committedRefunded = -(await db.OrderItems
                .Where(o => o.OriginalOrderItemId == original.Id)
                .SumAsync(o => (decimal?)o.Quantity, ct) ?? 0m);
            decimal draftRefunded = -(await db.CartItems
                .Where(c => c.OriginalOrderItemId == original.Id)
                .SumAsync(c => (decimal?)c.Quantity, ct) ?? 0m);
            decimal remaining = original.Quantity - committedRefunded - draftRefunded;
            if (request.Quantity > remaining)
                return Result.Failure<Response>(OrderItemErrors.RefundQuantityExceeded);

            DateTime now = clock.UtcNow;

            // Merge into an existing draft refund line for the same original (if any) instead of
            // creating a second one — accumulate Quantity only, keep that line's original reason/note.
            CartItem? existingDraft = await db.CartItems
                .FirstOrDefaultAsync(c => c.OriginalOrderItemId == original.Id, ct);

            CartItem cartItem;
            long orderId;

            if (existingDraft is not null)
            {
                existingDraft.Quantity -= request.Quantity;
                existingDraft.UpdatedAt = now;
                cartItem = existingDraft;
                orderId = existingDraft.OrderId;
                await db.SaveChangesAsync(ct);

                StaffAccount staffMerge = await db.StaffAccounts.FirstAsync(s => s.Id == currentStaff.StaffAccountId, ct);
                db.AuditLogs.Add(new AuditLog
                {
                    EntityType = nameof(Ticket),
                    EntityId = ticket.Id,
                    Action = "REFUND_ITEM",
                    ActorStaffAccountId = currentStaff.StaffAccountId,
                    ActorFullName = staffMerge.FullName,
                    Timestamp = now,
                    Summary = $"Refund {request.Quantity} x {original.ItemName} (merged into existing draft)"
                });
                await db.SaveChangesAsync(ct);
            }
            else
            {
                Order? order = await db.Orders
                    .FirstOrDefaultAsync(o => o.TicketId == ticket.Id && o.Status == OrderStatus.Draft, ct);
                if (order is null)
                {
                    short maxNo = await db.Orders.Where(o => o.TicketId == ticket.Id)
                        .Select(o => (short?)o.OrderNumber).MaxAsync(ct) ?? 0;
                    order = new Order
                    {
                        TicketId = ticket.Id,
                        OrderNumber = (short)(maxNo + 1),
                        Status = OrderStatus.Draft,
                        CreatedByStaffId = currentStaff.StaffAccountId,
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    db.Orders.Add(order);
                    await db.SaveChangesAsync(ct);
                }

                cartItem = new CartItem
                {
                    OrderId = order.Id,
                    ItemId = original.ItemId,
                    ItemCode = original.ItemCode,
                    ItemName = original.ItemName,
                    UomId = original.UomId,
                    UomCode = original.UomCode,
                    UomName = original.UomName,
                    Quantity = -request.Quantity,
                    UnitPrice = original.UnitPrice,
                    ChoicePricePerUnit = original.ChoicePricePerUnit,
                    VatPercent = original.VatPercent,
                    ServiceChargePercent = original.ServiceChargePercent,
                    ServiceChargeVatPercent = original.ServiceChargeVatPercent,
                    OriginalOrderItemId = original.Id,
                    CancellationReasonId = request.CancellationReasonId,
                    CancellationNote = request.CancellationNote,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                db.CartItems.Add(cartItem);
                await db.SaveChangesAsync(ct);

                // Set menu/combo: mirror the original's components onto the refund line so SendOrder creates
                // refund OrderItemDetails (each with its station snapshot). The kitchen then processes the
                // return per-component; the set's status flips only when every component is returned. Pricing
                // is unaffected — the parent line already carries ChoicePricePerUnit; components add no money.
                // Detail Quantity is a PER-UNIT ratio (scaled by the parent's Quantity at usage time), so a
                // later merge that only bumps the parent's Quantity needs no change here.
                var originalDetails = await db.OrderItemDetails
                    .Where(d => d.OrderItemId == original.Id)
                    .ToListAsync(ct);
                if (originalDetails.Count > 0)
                {
                    foreach (var d in originalDetails)
                    {
                        db.CartItemDetails.Add(new CartItemDetail
                        {
                            CartItemId = cartItem.Id,
                            ChoiceCategoryId = d.ChoiceCategoryId,
                            ItemId = d.ItemId,
                            ItemName = d.ItemName,
                            ComponentType = d.ComponentType,
                            Quantity = d.Quantity,
                            ExtraPrice = d.ExtraPrice,
                            Notes = d.Notes,
                            CreatedAt = now,
                            UpdatedAt = now
                        });
                    }
                    await db.SaveChangesAsync(ct);
                }

                orderId = order.Id;

                StaffAccount staffNew = await db.StaffAccounts.FirstAsync(s => s.Id == currentStaff.StaffAccountId, ct);
                db.AuditLogs.Add(new AuditLog
                {
                    EntityType = nameof(Ticket),
                    EntityId = ticket.Id,
                    Action = "REFUND_ITEM",
                    ActorStaffAccountId = currentStaff.StaffAccountId,
                    ActorFullName = staffNew.FullName,
                    Timestamp = now,
                    Summary = $"Refund {request.Quantity} x {original.ItemName}"
                });
                await db.SaveChangesAsync(ct);
            }

            await cartRecompute.RecomputeAsync(orderId, ct);
            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"Refund.AddLine(ticketId={ticket.Id})", ct);

            return Result.Success(new Response(cartItem.Id, orderId, cartItem.Quantity));
        }
    }
}
