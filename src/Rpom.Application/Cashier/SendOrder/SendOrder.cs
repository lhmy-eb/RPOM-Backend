using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Printing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.DiscountPolicies;
using Rpom.Application.Common;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.SendOrder;

/// <summary>
///     Send the ticket's DRAFT cart to the kitchen: copy CartItem→OrderItem (+ details), snapshot
///     each item's KitchenStationId at send time, flip the order DRAFT→SENT, clear the cart, then
///     recompute the ticket. After recompute, auto-evaluates IsAutoApply discount policies and
///     applies the best match (if any). Bumps FLOOR_PLAN + KITCHEN (+ PRICING if discount applied).
///     Requires the table lock.
/// </summary>
public static class SendOrder
{
    /// <param name="CartItemIds">
    ///     Cart lines to send. Null/empty = send the whole cart. When a strict subset is given,
    ///     the kept lines are moved to a new DRAFT order (next batch) and only the selected lines
    ///     are sent in the current order.
    /// </param>
    public sealed record Command(long TicketId, IReadOnlyList<long>? CartItemIds) : ICommand<Response>;

    public sealed record Response(long OrderId, short OrderNumber, int ItemCount, decimal TotalAmount);

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard guard,
        ITicketRecomputeService ticketRecompute,
        IStockAvailabilityService stockAvailability,
        IVersionService versionService,
        IPrintJobEnqueuer printEnqueuer) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var ticket = await db.Tickets
                .Where(t => t.Id == request.TicketId)
                .Select(t => new { t.Id, t.TableId, t.AreaId, t.Status, t.SplitFromTicketId })
                .FirstOrDefaultAsync(ct);
            if (ticket is null)
            {
                return Result.Failure<Response>(TicketErrors.NotFound);
            }

            if (ticket.Status != TicketStatus.Open)
            {
                return Result.Failure<Response>(TicketErrors.NotOpen);
            }

            if (ticket.SplitFromTicketId is not null)
            {
                return Result.Failure<Response>(TicketErrors.SplitTicketReadOnly);
            }

            Result held = await guard.EnsureHeldAsync(ticket.TableId, currentStaff.StaffAccountId, ct);
            if (held.IsFailure)
            {
                return Result.Failure<Response>(held.Error);
            }

            Order? order = await db.Orders
                .FirstOrDefaultAsync(o => o.TicketId == ticket.Id && o.Status == OrderStatus.Draft, ct);
            if (order is null)
            {
                return Result.Failure<Response>(OrderErrors.EmptyCart);
            }

            List<CartItem> cartItems = await db.CartItems.Where(c => c.OrderId == order.Id).ToListAsync(ct);
            if (cartItems.Count == 0)
            {
                return Result.Failure<Response>(OrderErrors.EmptyCart);
            }

            // Partition the cart into lines sent now vs kept for a later batch.
            List<CartItem> selected, kept;
            if (request.CartItemIds is { Count: > 0 } ids)
            {
                var idSet = ids.ToHashSet();
                var known = cartItems.Select(c => c.Id).ToHashSet();
                if (!idSet.All(known.Contains))
                {
                    return Result.Failure<Response>(OrderErrors.CartItemNotFound);
                }

                selected = cartItems.Where(c => idSet.Contains(c.Id)).ToList();
                kept = cartItems.Where(c => !idSet.Contains(c.Id)).ToList();
            }
            else
            {
                selected = cartItems;
                kept = [];
            }

            if (selected.Count == 0)
            {
                return Result.Failure<Response>(OrderErrors.EmptyCart);
            }

            // Chặn gửi bếp món đang bị khoá out-of-stock tại area của phiếu — kể cả món đã
            // được thêm vào cart TRƯỚC khi khoá. Gồm cả component/modifier của set menu
            // (CartItemDetail). Dòng refund (Quantity < 0) là trả hàng, không chặn.
            var positiveSelectedIds = selected.Where(c => c.Quantity > 0).Select(c => c.Id).ToList();
            // Món cấp cart (kể cả set menu cha): chặn bởi BẤT KỲ khoá nào (bán lẻ hay set menu).
            var topLevelItemIds = selected
                .Where(c => c.Quantity > 0).Select(c => c.ItemId).Distinct().ToList();
            // Component/modifier của set menu (CartItemDetail): chỉ chặn bởi khoá ÁP SET MENU.
            var detailItemIds = await db.CartItemDetails
                .Where(d => positiveSelectedIds.Contains(d.CartItemId))
                .Select(d => d.ItemId).Distinct().ToListAsync(ct);

            bool topLevelLocked = topLevelItemIds.Count > 0 && await db.ItemAreaLocks.AnyAsync(
                l => l.AreaId == ticket.AreaId && topLevelItemIds.Contains(l.ItemId), ct);
            bool detailLocked = detailItemIds.Count > 0 && await db.ItemAreaLocks.AnyAsync(
                l => l.AreaId == ticket.AreaId && detailItemIds.Contains(l.ItemId) && l.AppliesToSetMenu, ct);
            if (topLevelLocked || detailLocked)
            {
                return Result.Failure<Response>(ItemErrors.Locked);
            }

            // Low-stock gate TRƯỚC khi gửi: tồn khả dụng = tồn hiện tại − mọi demand PENDING − demand của cart
            // đang gửi (pool chung mọi khu bếp). Nếu tồn khả dụng của bất kỳ nguyên liệu/hàng stockable < định
            // mức (LowStockThreshold) → chặn toàn bộ, không gửi gì; trả 409 kèm message liệt kê món + vật liệu.
            var shortages = await stockAvailability.CheckCartAsync(
                selected.Where(c => c.Quantity > 0).Select(c => c.Id).ToList(), ct);
            if (shortages.Count > 0)
            {
                string detail = string.Join(" | ", shortages.Select(s =>
                    $"{s.ItemName}(#{s.ItemId}): " + string.Join(", ", s.Shortages.Select(m =>
                        $"{m.ItemName}(#{m.ItemId}) còn {Fmt(m.Available)}/định mức {Fmt(m.Threshold)}"))));
                return Result.Failure<Response>(Error.Conflict(
                    "Order.InsufficientStock",
                    "Không đủ tồn kho để gửi bếp (dưới định mức tồn tối thiểu): " + detail));
            }

            DateTime now = clock.UtcNow;

            // Partial send: move the KEPT lines to a NEW draft order (next batch number), so the
            // current order — now holding only the sent lines — keeps its batch number on SENT.
            // This preserves the "Đợt 1, Đợt 2" ordering (sent-now batch is the earlier number).
            if (kept.Count > 0)
            {
                short maxNo = await db.Orders.Where(o => o.TicketId == ticket.Id)
                    .Select(o => (short?)o.OrderNumber).MaxAsync(ct) ?? 0;
                var nextDraft = new Order
                {
                    TicketId = ticket.Id,
                    OrderNumber = (short)(maxNo + 1),
                    Status = OrderStatus.Draft,
                    CreatedByStaffId = currentStaff.StaffAccountId,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                db.Orders.Add(nextDraft);
                await db.SaveChangesAsync(ct); // need nextDraft.Id to reassign kept lines

                foreach (CartItem k in kept)
                {
                    k.OrderId = nextDraft.Id;
                    k.UpdatedAt = now;
                }
            }

            var selectedIds = selected.Select(c => c.Id).ToList();
            List<CartItemDetail> cartDetails = await db.CartItemDetails
                .Where(d => selectedIds.Contains(d.CartItemId))
                .ToListAsync(ct);
            var detailsByCart = cartDetails.GroupBy(d => d.CartItemId)
                .ToDictionary(g => g.Key, g => g.ToList());

            // Snapshot each sent item's kitchen station at send time — line items AND set components,
            // so set components get their own per-station kitchen lifecycle.
            var itemIds = selected.Select(c => c.ItemId)
                .Concat(cartDetails.Select(d => d.ItemId))
                .Distinct().ToList();
            var kitchenByItem = await db.Items
                .Where(i => itemIds.Contains(i.Id))
                .Select(i => new { i.Id, i.KitchenStationId })
                .ToListAsync(ct);
            var stationByItem = kitchenByItem.ToDictionary(x => x.Id, x => x.KitchenStationId);

            foreach (CartItem c in selected)
            {
                var orderItem = new OrderItem
                {
                    OrderId = order.Id,
                    TicketId = ticket.Id,
                    ItemId = c.ItemId,
                    ItemCode = c.ItemCode,
                    ItemName = c.ItemName,
                    UomId = c.UomId,
                    UomCode = c.UomCode,
                    UomName = c.UomName,
                    Quantity = c.Quantity,
                    UnitPrice = c.UnitPrice,
                    ChoicePricePerUnit = c.ChoicePricePerUnit,
                    VatPercent = c.VatPercent,
                    ServiceChargePercent = c.ServiceChargePercent,
                    ServiceChargeVatPercent = c.ServiceChargeVatPercent,
                    KitchenStationId = stationByItem.GetValueOrDefault(c.ItemId),
                    Status = OrderItemStatus.Pending,
                    OriginalOrderItemId = c.OriginalOrderItemId,
                    CancellationReasonId = c.CancellationReasonId,
                    CancellationNote = c.CancellationNote,
                    SentAt = now,
                    Notes = c.Notes,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                db.OrderItems.Add(orderItem);
                await db.SaveChangesAsync(ct); // need orderItem.Id for its details

                foreach (CartItemDetail d in detailsByCart.GetValueOrDefault(c.Id) ?? [])
                {
                    db.OrderItemDetails.Add(new OrderItemDetail
                    {
                        OrderItemId = orderItem.Id,
                        ChoiceCategoryId = d.ChoiceCategoryId,
                        ItemId = d.ItemId,
                        ItemName = d.ItemName,
                        ComponentType = d.ComponentType,
                        Quantity = d.Quantity,
                        ExtraPrice = d.ExtraPrice,
                        Notes = d.Notes,
                        KitchenStationId = stationByItem.GetValueOrDefault(d.ItemId),
                        Status = OrderItemStatus.Pending,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                }
            }

            // Clear the sent lines from the cart and flip the order to SENT.
            db.CartItems.RemoveRange(selected);
            order.Status = OrderStatus.Sent;
            order.SentAt = now;
            order.UpdatedAt = now;

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == currentStaff.StaffAccountId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticket.Id,
                Action = "SEND_KITCHEN",
                ActorStaffAccountId = currentStaff.StaffAccountId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Order #{order.OrderNumber} sent: {selected.Count} items (ticket {ticket.Id})"
            });

            // Refund lines (negative-qty CartItems linked to an original DONE OrderItem) get their own
            // REFUND audit, keyed to the TICKET: GetTicketAuditLog filters on
            // (EntityType == "Ticket" && EntityId == ticketId), so an OrderItem-keyed row would
            // never surface in the ticket's history. The original line is named in the Summary.
            foreach (CartItem c in selected.Where(c => c.OriginalOrderItemId is not null))
            {
                db.AuditLogs.Add(new AuditLog
                {
                    EntityType = nameof(Ticket),
                    EntityId = ticket.Id,
                    Action = "REFUND",
                    ActorStaffAccountId = currentStaff.StaffAccountId,
                    ActorFullName = staff.FullName,
                    Timestamp = now,
                    Summary =
                        $"Refund {Math.Abs(c.Quantity)} x {c.ItemName} "
                        + $"(original OrderItem #{c.OriginalOrderItemId!.Value})"
                });
            }
            await db.SaveChangesAsync(ct);

            // Enqueue kitchen print jobs for the items just sent (BEP).
            var sentOrderItemIds = await db.OrderItems
                .Where(oi => oi.OrderId == order.Id)
                .Select(oi => oi.Id)
                .ToListAsync(ct);
            await printEnqueuer.EnqueueKitchenJobsAsync(sentOrderItemIds, ct);
            await db.SaveChangesAsync(ct);

            await ticketRecompute.RecomputeAsync(ticket.Id, ct);
            await db.SaveChangesAsync(ct);

            // ---- Auto-apply discount ----
            var discountApplied = await TryAutoApplyDiscountAsync(ticket.Id, ct);
            if (discountApplied)
            {
                await ticketRecompute.RecomputeAsync(ticket.Id, ct);
                await db.SaveChangesAsync(ct);
            }

            await versionService.BumpAsync(VersionScopes.FloorPlan, $"Order.Send(ticketId={ticket.Id})", ct);
            await versionService.BumpAsync(VersionScopes.Kitchen, $"Order.Send(ticketId={ticket.Id})", ct);
            if (discountApplied)
            {
                await versionService.BumpAsync(VersionScopes.Pricing, $"Discount.AutoApply(ticketId={ticket.Id})", ct);
            }

            decimal totalAmount = await db.Tickets.Where(t => t.Id == ticket.Id)
                .Select(t => t.TotalAmount).FirstAsync(ct);

            return Result.Success(new Response(order.Id, order.OrderNumber, selected.Count, totalAmount));
        }

        /// <summary>Trim trailing zeros for stock quantities shown in the insufficient-stock message.</summary>
        private static string Fmt(decimal value) =>
            value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// Evaluate all active auto-apply policies against the ticket, pick the best match,
        /// and apply it. Returns true when a discount was applied (caller must recompute).
        /// </summary>
        private async Task<bool> TryAutoApplyDiscountAsync(long ticketId, CancellationToken ct)
        {
            // Ranking uses a strict >, so ties fall to whichever row is iterated first. Without a
            // total order that was whatever Postgres happened to return, and two policies worth the
            // same money could print a different name on the bill from one run to the next. Oldest
            // policy wins a tie; DisplayOrder is not unique, so Id settles conditions too.
            var policies = await db.DiscountPolicies
                .Where(p => p.IsAutoApply && p.IsActive)
                .OrderBy(p => p.Id)
                .Include(p => p.Conditions.OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id))
                .ToListAsync(ct);

            if (policies.Count == 0)
            {
                return false;
            }

            var ticket = await db.Tickets
                .Where(t => t.Id == ticketId)
                .Select(t => new { t.Id, t.AreaId, t.Subtotal, t.IsDiscountManual })
                .FirstAsync(ct);

            // The cashier's manual discount choice (applied or removed by hand) wins for the
            // ticket's lifetime — auto-apply must never override it. See discount-manual-override spec.
            if (ticket.IsDiscountManual)
            {
                return false;
            }

            var orderItems = await db.OrderItems
                .Where(o => o.TicketId == ticketId && o.Status != OrderItemStatus.Cancelled)
                .ToListAsync(ct);

            var buckets = orderItems
                .GroupBy(o => o.ItemId)
                .Select(g => new DiscountEvaluator.ItemBucket(
                    g.Key, g.Sum(o => o.Quantity), g.Sum(o => o.LineSubtotal)))
                .ToList();

            // Thứ theo giờ Việt Nam: DaysOfWeek của policy là thứ người ta nhìn trên lịch, còn
            // UtcNow.DayOfWeek vẫn là hôm qua suốt 00:00–07:00 (VN = UTC+7).
            int today = VietnamTime.IsoDayOfWeek(clock.UtcNow);

            DiscountEvaluator.Result? bestEval = null;
            DiscountPolicy? bestPolicy = null;

            foreach (var p in policies)
            {
                var specs = p.Conditions.Select(c => new DiscountEvaluator.ConditionSpec(
                    c.ThresholdAmount, c.ItemId, c.QuantityThreshold,
                    c.AreaId, c.ApplyType, c.DiscountValue)).ToList();

                var r = DiscountEvaluator.Evaluate(
                    p.DiscountType, p.DaysOfWeek, today,
                    ticket.Subtotal, ticket.AreaId, buckets, specs);

                if (r is not null && (bestEval is null
                    || r.EffectiveDiscountAmount > bestEval.EffectiveDiscountAmount))
                {
                    bestEval = r;
                    bestPolicy = p;
                }
            }

            if (bestEval is null || bestPolicy is null)
            {
                return false;
            }

            var ticketEntity = await db.Tickets.FirstAsync(t => t.Id == ticketId, ct);
            ticketEntity.DiscountPolicyId = bestPolicy.Id;

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == currentStaff.StaffAccountId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticketId,
                Action = "APPLY_DISCOUNT",
                ActorStaffAccountId = currentStaff.StaffAccountId,
                ActorFullName = staff.FullName,
                Timestamp = clock.UtcNow,
                Summary = $"Auto discount \"{bestPolicy.Code}\" applied: "
                          + string.Join(", ", bestEval.Matches.Select(m =>
                              m.ItemId is { } id
                                  ? $"item {id} {m.ApplyType} {m.DiscountValue}"
                                  : $"{m.ApplyType} {m.DiscountValue}"))
            });

            // Percents derived by TicketRecomputeService; caller recomputes after this returns.
            return true;
        }
    }
}
