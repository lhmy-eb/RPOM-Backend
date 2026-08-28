using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Application.Cashier.MergeTicket;
public static class MergeTicket
{
    public sealed record Command(long SourceTicketId, long DestinationTicketId) : ICommand<Response>;

    public sealed record Response(
        long SourceTicketId,
        string SourceStatus,
        long DestinationTicketId,
        int MovedOrderCount,
        int MovedPaymentCount,
        long DestinationTotalAmount,
        long DestinationPaidAmount);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.SourceTicketId).GreaterThan(0);
            RuleFor(x => x.DestinationTicketId).GreaterThan(0);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard guard,
        IConfigValueService config,
        ITicketRecomputeService ticketRecompute,
        IRefreshPaymentTotalsService refreshPayments,
        IVersionService versionService,
        ITicketTableModeService modeService,
        ITableRowLockService rowLock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            if (request.SourceTicketId == request.DestinationTicketId)
                return Result.Failure<Response>(TicketErrors.MergeSameTicket);

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            var discoveredTickets = await db.Tickets
                .AsNoTracking()
                .Where(t => t.Id == request.SourceTicketId || t.Id == request.DestinationTicketId)
                .Select(t => new { t.Id, t.TableId, t.Status })
                .ToListAsync(ct);
            var discoveredSource = discoveredTickets.FirstOrDefault(t => t.Id == request.SourceTicketId);
            var discoveredDestination = discoveredTickets.FirstOrDefault(t => t.Id == request.DestinationTicketId);
            if (discoveredSource is null || discoveredDestination is null)
                return Result.Failure<Response>(TicketErrors.NotFound);

            if (discoveredSource.Status != TicketStatus.Open || discoveredDestination.Status != TicketStatus.Open)
                return Result.Failure<Response>(TicketErrors.NotOpen);

            var assignmentInfo = await db.TicketTableAssignments
                .AsNoTracking()
                .Where(x => x.TicketId == request.SourceTicketId || x.TicketId == request.DestinationTicketId)
                .Select(x => new { x.TicketId, x.TableId, x.Table.AreaId })
                .ToListAsync(ct);
            TicketTableMode mode = await modeService.GetModeAsync(ct);
            if (mode == TicketTableMode.Restaurant
                && assignmentInfo.Select(x => x.AreaId).Distinct().Count() != 1)
            {
                return Result.Failure<Response>(TicketErrors.MergeDifferentArea);
            }

            foreach (int primaryTableId in new[] { discoveredSource.TableId, discoveredDestination.TableId }
                         .Distinct()
                         .Order())
            {
                Result held = await guard.EnsureHeldAsync(primaryTableId, staffId, ct);
                if (held.IsFailure) return Result.Failure<Response>(held.Error);
            }
            await rowLock.LockAsync(assignmentInfo.Select(x => x.TableId), ct);

            Ticket? source = await db.Tickets.FirstOrDefaultAsync(t => t.Id == request.SourceTicketId, ct);
            if (source is null) return Result.Failure<Response>(TicketErrors.NotFound);
            Ticket? dest = await db.Tickets.FirstOrDefaultAsync(t => t.Id == request.DestinationTicketId, ct);
            if (dest is null) return Result.Failure<Response>(TicketErrors.NotFound);

            if (source.Status != TicketStatus.Open || dest.Status != TicketStatus.Open)
                return Result.Failure<Response>(TicketErrors.NotOpen);

            List<int> discoveredSourceTableIds = assignmentInfo
                .Where(x => x.TicketId == source.Id)
                .Select(x => x.TableId)
                .ToList();
            if (discoveredSourceTableIds.Count == 0) discoveredSourceTableIds.Add(discoveredSource.TableId);
            List<int> discoveredDestinationTableIds = assignmentInfo
                .Where(x => x.TicketId == dest.Id)
                .Select(x => x.TableId)
                .ToList();
            if (discoveredDestinationTableIds.Count == 0)
                discoveredDestinationTableIds.Add(discoveredDestination.TableId);
            if (!await TicketTableOwnershipLockSet.StillMatchesAsync(
                    db, source.Id, discoveredSource.TableId, discoveredSourceTableIds, ct)
                || !await TicketTableOwnershipLockSet.StillMatchesAsync(
                    db, dest.Id, discoveredDestination.TableId, discoveredDestinationTableIds, ct))
            {
                return Result.Failure<Response>(TicketErrors.TableOwnershipChanged);
            }

            if (source.AreaId != dest.AreaId)
                return Result.Failure<Response>(TicketErrors.MergeDifferentArea);

            // Phiếu tách chỉ hoàn tác được về đúng phiếu đã sinh ra nó. Gộp sang phiếu khác sẽ dời
            // tiền của nhóm khách sang bàn khác và bỏ rơi bàn gốc (nguồn không có assignment nên
            // synchronizer nhận tập rỗng và không tính lại trạng thái bàn).
            if (source.SplitFromTicketId is not null
                && (dest.Id != source.SplitFromTicketId.Value || dest.Status != TicketStatus.Open))
            {
                return Result.Failure<Response>(TicketErrors.SplitTicketMergeMustTargetParent);
            }

            if (dest.SplitFromTicketId is not null)
            {
                return Result.Failure<Response>(TicketErrors.SplitTicketCannotBeMergeDestination);
            }

            // Cash Drawer Session is OPEN (same area ==> same counter)
            bool drawerOpen = await db.CashDrawerSessions
                .AnyAsync(d => d.CounterId == dest.CounterId && d.Status == CashDrawerStatus.Open, ct);
            if (!drawerOpen) return Result.Failure<Response>(TicketErrors.NoOpenCashDrawer);

            // Do not merge if there are pending payments (e.g., unconfirmed QR) on either ticket
            bool anyPending = await db.TicketPaymentDetails
                .AnyAsync(p => (p.TicketId == source.Id || p.TicketId == dest.Id)
                               && p.Status == TicketPaymentStatus.Pending, ct);
            if (anyPending) return Result.Failure<Response>(PaymentErrors.PendingPaymentExists);

            // DESTINATIOn table (ticket): If currently locked by ANOTHER staff member (active lock), prevent merging
            // (Available / old lock expired / locked by current staff -> allow)
            if (dest.TableId != source.TableId)
            {
                int ttl = await config.GetIntAsync(
                    ConfigCodes.TableLockTtlSeconds, ITableOperationGuard.DefaultTtlSeconds, ct);
                DateTime cutoff = now.AddSeconds(-ttl);
                TableLock? destLock = await db.TableLocks
                    .FirstOrDefaultAsync(l => l.TableId == dest.TableId, ct);
                if (destLock is not null
                    && destLock.StaffAccountId != staffId
                    && destLock.LastHeartbeatAt >= cutoff)
                {
                    return Result.Failure<Response>(TableLockErrors.HeldByOther(destLock.StaffName));
                }
            }

            // Load source data to be transferred (keep reference for cloning later)
            var orders = await db.Orders
                .Where(o => o.TicketId == source.Id
                            && (o.Status == OrderStatus.Sent
                                || o.Status == OrderStatus.Processing
                                || o.Status == OrderStatus.Done))
                .Include(o => o.OrderItems)
                    .ThenInclude(oi => oi.Details)
                .ToListAsync(ct);

            var payments = await db.TicketPaymentDetails
                .Where(p => p.TicketId == source.Id && p.Status != TicketPaymentStatus.Deleted)
                .ToListAsync(ct);

            // Renumber the incoming order batches: sequentially continuing from the highest batch number currently existing in the target
            short maxDestOrderNo = await db.Orders
                .Where(o => o.TicketId == dest.Id)
                .Select(o => (short?)o.OrderNumber)
                .MaxAsync(ct) ?? (short)0;
            short nextOrderNo = (short)(maxDestOrderNo + 1);

            // --- B1: chuyển bản gốc sang hoá đơn đích (chỉ đổi TicketId) ---
            foreach (Order o in orders.OrderBy(o => o.OrderNumber).ThenBy(o => o.Id))
            {
                o.TicketId = dest.Id;
                o.OrderNumber = nextOrderNo++;
                o.UpdatedAt = now;
                foreach (OrderItem oi in o.OrderItems)
                {
                    oi.TicketId = dest.Id;
                    oi.UpdatedAt = now;
                }
            }
            foreach (TicketPaymentDetail p in payments)
            {
                p.TicketId = dest.Id;
                p.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct); // commit moves so recompute (DB query) thấy được

            // --- B2: tính lại tiền cho cả hai hoá đơn ---
            await ticketRecompute.RecomputeAsync(dest.Id, ct);
            await refreshPayments.RefreshAsync(dest.Id, ct);
            await ticketRecompute.RecomputeAsync(source.Id, ct);   // nguồn còn lại 0 (đã chuyển hết)
            await refreshPayments.RefreshAsync(source.Id, ct);

            // --- B3: tạo bản copy huỷ trên hoá đơn nguồn (lưu vết) ---
            // Bản copy cần OrderNumber DUY NHẤT trong hoá đơn nguồn (constraint ux_order_ticket_sequence)
            short maxSrcOrderNo = await db.Orders
                .Where(o => o.TicketId == source.Id)
                .Select(o => (short?)o.OrderNumber)
                .MaxAsync(ct) ?? (short)0;
            short nextSrcOrderNo = (short)(maxSrcOrderNo + 1);

            foreach (Order o in orders)
            {
                var orderCopy = new Order
                {
                    TicketId = source.Id,
                    OrderNumber = nextSrcOrderNo++,
                    Status = OrderStatus.Deleted, // DELETED order
                    SentAt = o.SentAt,
                    CreatedByStaffId = o.CreatedByStaffId,
                    Notes = o.Notes,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                db.Orders.Add(orderCopy);

                foreach (OrderItem oi in o.OrderItems)
                {
                    var itemCopy = new OrderItem
                    {
                        Order = orderCopy,
                        TicketId = source.Id,
                        ItemId = oi.ItemId,
                        ItemCode = oi.ItemCode,
                        ItemName = oi.ItemName,
                        UomId = oi.UomId,
                        UomCode = oi.UomCode,
                        UomName = oi.UomName,
                        Quantity = oi.Quantity,
                        UnitPrice = oi.UnitPrice,
                        ChoicePricePerUnit = oi.ChoicePricePerUnit,
                        VatPercent = oi.VatPercent,
                        ServiceChargePercent = oi.ServiceChargePercent,
                        ServiceChargeVatPercent = oi.ServiceChargeVatPercent,
                        LineSubtotal = oi.LineSubtotal,
                        LineDiscountPercent = oi.LineDiscountPercent,
                        LineDiscountAmount = oi.LineDiscountAmount,
                        TicketDiscountPercent = oi.TicketDiscountPercent,
                        TicketDiscountAmount = oi.TicketDiscountAmount,
                        TotalDiscountAmount = oi.TotalDiscountAmount,
                        ServiceChargeAmount = oi.ServiceChargeAmount,
                        VatItemAmount = oi.VatItemAmount,
                        VatScAmount = oi.VatScAmount,
                        VatAmount = oi.VatAmount,
                        LineTotal = oi.LineTotal,
                        KitchenStationId = oi.KitchenStationId,
                        Status = OrderItemStatus.Cancelled,
                        SentAt = oi.SentAt,
                        CancelledAt = now,
                        CancelledByStaffId = staffId,
                        CancellationNote = $"Merged into ticket {dest.Code}",
                        Notes = oi.Notes,
                        CreatedAt = now,
                        UpdatedAt = now,
                    };
                    db.OrderItems.Add(itemCopy);

                    foreach (OrderItemDetail d in oi.Details)
                    {
                        db.OrderItemDetails.Add(new OrderItemDetail
                        {
                            OrderItem = itemCopy,
                            ChoiceCategoryId = d.ChoiceCategoryId,
                            ItemId = d.ItemId,
                            ItemName = d.ItemName,
                            ComponentType = d.ComponentType,
                            Quantity = d.Quantity,
                            ExtraPrice = d.ExtraPrice,
                            Notes = d.Notes,
                            CreatedAt = now,
                        });
                    }
                }
            }

            // Payment copy (CANCELLED) — giữ liên kết cha-con (dòng tiền thối) trong cụm copy
            var paymentCopyByOldId = new Dictionary<long, TicketPaymentDetail>();
            foreach (TicketPaymentDetail p in payments)
            {
                var copy = new TicketPaymentDetail
                {
                    TicketId = source.Id,
                    PaymentMethodId = p.PaymentMethodId,
                    Amount = p.Amount,
                    Status = TicketPaymentStatus.Cancelled,
                    ProcessedAt = now,
                    ProcessedByStaffId = p.ProcessedByStaffId,
                    TransactionRef = null, // bản copy huỷ không mang vendor tx ref
                    Notes = p.Notes,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                db.TicketPaymentDetails.Add(copy);
                paymentCopyByOldId[p.Id] = copy;
            }
            foreach (TicketPaymentDetail p in payments.Where(p => p.ParentPaymentDetailId is not null))
            {
                if (paymentCopyByOldId.TryGetValue(p.Id, out var childCopy)
                    && paymentCopyByOldId.TryGetValue(p.ParentPaymentDetailId!.Value, out var parentCopy))
                {
                    childCopy.ParentPaymentDetail = parentCopy;
                }
            }

            // Cộng dồn số khách của nguồn vào đích.
            dest.GuestCount = (short)(dest.GuestCount + source.GuestCount);
            dest.UpdatedAt = now;

            // --- B4: huỷ hoá đơn nguồn + trả bàn ---
            int? mergeReasonId = await db.CancellationReasons
                .Where(r => r.Code == "MERGE" && r.IsActive)
                .Select(r => (int?)r.Id)
                .FirstOrDefaultAsync(ct);

            source.Status = TicketStatus.Cancelled;
            source.CancelledAt = now;
            source.CancellationReasonId = mergeReasonId;
            source.CancellationNote = $"Merged into ticket {dest.Code}";
            source.UpdatedAt = now;

            List<TicketTableAssignment> sourceAssignments = await db.TicketTableAssignments
                .Where(x => x.TicketId == source.Id)
                .ToListAsync(ct);
            List<int> sourceAssignmentTableIds = sourceAssignments.Select(x => x.TableId).ToList();
            HashSet<int> destinationTableIds = (await db.TicketTableAssignments
                    .AsNoTracking()
                    .Where(x => x.TicketId == dest.Id)
                    .Select(x => x.TableId)
                    .ToListAsync(ct))
                .ToHashSet();
            db.TicketTableAssignments.RemoveRange(sourceAssignments);
            if (mode == TicketTableMode.Restaurant)
            {
                foreach (TicketTableAssignment assignment in sourceAssignments)
                {
                    if (destinationTableIds.Add(assignment.TableId))
                    {
                        db.TicketTableAssignments.Add(new TicketTableAssignment
                        {
                            TicketId = dest.Id,
                            TableId = assignment.TableId,
                            IsPrimary = false,
                            AssignedAt = now
                        });
                    }
                }
            }

            // Nhả khoá thao tác của bàn nguồn (ticket nguồn đã CANCELLED, không thao tác tiếp).
            // Giữ lại khoá bàn đích vì cashier còn làm việc trên hoá đơn đích. Khi nguồn và đích
            // dùng chung một bàn (gộp phiếu cùng bàn, hoặc hoàn tác tách tại chỗ) thì nhả khoá sẽ
            // cướp mất khoá mà cashier còn đang cần cho phiếu đích.
            if (source.TableId != dest.TableId)
            {
                TableLock? sourceLock = await db.TableLocks
                    .FirstOrDefaultAsync(
                        l => l.TableId == source.TableId && l.StaffAccountId == staffId, ct);
                if (sourceLock is not null)
                    db.TableLocks.Remove(sourceLock);
            }

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = source.Id,
                Action = "MERGE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Merged ticket {source.Code} → {dest.Code} | {orders.Count} order(s), {payments.Count} payment(s)",
            });
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = dest.Id,
                Action = "MERGE_RECEIVE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Received merged ticket {source.Code} | {orders.Count} order(s), {payments.Count} payment(s)",
            });

            try
            {
                await db.SaveChangesAsync(ct);
                // Hợp thêm bàn của nguồn: no-op với phiếu có sở hữu bàn (bàn chính đã nằm trong
                // danh sách), và là đường duy nhất để bàn của một phiếu tách được tính lại.
                await TicketTableStatusSynchronizer.RefreshAsync(
                    db,
                    sourceAssignmentTableIds.Append(source.TableId).Distinct(),
                    now,
                    ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Result.Failure<Response>(PaymentErrors.ConcurrencyConflict);
            }

            await versionService.BumpAsync(VersionScopes.FloorPlan, $"Ticket.Merge(src={source.Id},dest={dest.Id})", ct);
            await versionService.BumpAsync(VersionScopes.Kitchen, $"Ticket.Merge(src={source.Id},dest={dest.Id})", ct);
            await versionService.BumpAsync(VersionScopes.Pricing, $"Ticket.Merge(src={source.Id},dest={dest.Id})", ct);

            return Result.Success(new Response(
                source.Id, source.Status,
                dest.Id,
                orders.Count, payments.Count,
                (long)dest.TotalAmount, (long)dest.PaidAmount));
        }
    }
}
