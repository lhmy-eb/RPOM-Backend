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

namespace Rpom.Application.Cashier.SplitTicket;

/// <summary>
///     Tách món từ hoá đơn nguồn sang hoá đơn đích (cùng khu vực).
///     <para>Điều kiện:</para>
///     <list type="bullet">
///         <item>Hoá đơn nguồn tồn tại + OPEN.</item>
///         <item>Đích: hoặc <c>DestinationTicketId</c> (có sẵn, OPEN, cùng area) HOẶC
///             <c>DestinationTableId</c> (mở hoá đơn đích mới trên bàn cùng area).</item>
///         <item>Quầy của khu vực đang có ca tiền mặt (CashDrawerSession) OPEN.</item>
///         <item>Không hoá đơn nào còn payment PENDING.</item>
///     </list>
///     <para>Tách: mỗi món tách với số lượng ≤ số RÒNG ở nguồn (đã gọi trừ đã trả). Dòng ở nguồn
///     luôn chỉ bị GIẢM số lượng — không bao giờ bị dời sang phiếu đích — và phiếu đích luôn nhận
///     một dòng MỚI. Dòng hoàn trả ở lại phiếu nguồn: lần trả đó thuộc về khách của phiếu nguồn.
///     Dòng nguồn bị rút cạn (chỉ xảy ra khi không có hoàn trả và tách trọn vẹn) chuyển CANCELLED,
///     giữ lại làm dấu vết đã gửi bếp. Món giữ nguyên trạng thái bếp. Đợt ở nguồn không còn món
///     active sẽ chuyển DELETED. Tính lại tiền cho cả hai hoá đơn.</para>
/// </summary>
public static class SplitTicket
{
    public sealed record SplitItemInput(long OrderItemId, decimal Quantity);

    public sealed record Command(
        long SourceTicketId,
        long? DestinationTicketId,
        int? DestinationTableId,
        short? GuestCount,
        short? MovedGuestCount,
        IReadOnlyList<SplitItemInput> Items) : ICommand<Response>;

    public sealed record Response(
        long SourceTicketId,
        long DestinationTicketId,
        string DestinationTicketCode,
        bool DestinationCreated,
        int MovedItemCount,
        long SourceTotalAmount,
        long DestinationTotalAmount);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.SourceTicketId).GreaterThan(0);
            RuleFor(x => x.Items).NotEmpty();
            RuleForEach(x => x.Items).ChildRules(i =>
            {
                i.RuleFor(x => x.OrderItemId).GreaterThan(0);
                i.RuleFor(x => x.Quantity).GreaterThan(0);
            });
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
        ITableRowLockService rowLock,
        IReservationHoldGuard reservationHoldGuard) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;
            TicketTableMode mode = await modeService.GetModeAsync(ct);

            // Just have one of DestinationTicketId and DestinationTableId, not both
            bool hasDestTicket = request.DestinationTicketId is > 0;
            bool hasDestTable = request.DestinationTableId is > 0;
            if (mode == TicketTableMode.Restaurant && hasDestTicket)
                return Result.Failure<Response>(TicketErrors.SplitRestaurantDestinationTicketNotAllowed);
            if (hasDestTicket == hasDestTable)
                return Result.Failure<Response>(TicketErrors.SplitDestinationInvalid);

            // Item not duplicate + quantity > 0
            var moveById = new Dictionary<long, decimal>();
            foreach (var it in request.Items)
            {
                if (it.Quantity <= 0) return Result.Failure<Response>(TicketErrors.SplitItemInvalid);
                if (!moveById.TryAdd(it.OrderItemId, it.Quantity))
                    return Result.Failure<Response>(TicketErrors.SplitItemInvalid);  // dupliacate OrderItemId
            }
            if (moveById.Count == 0) return Result.Failure<Response>(TicketErrors.SplitNoItems);

            var sourceDiscovery = await db.Tickets
                .AsNoTracking()
                .Where(t => t.Id == request.SourceTicketId)
                .Select(t => new { t.TableId, t.Status })
                .FirstOrDefaultAsync(ct);
            if (sourceDiscovery is null) return Result.Failure<Response>(TicketErrors.NotFound);
            if (sourceDiscovery.Status != TicketStatus.Open) return Result.Failure<Response>(TicketErrors.NotOpen);

            int destinationPhysicalTableId;
            if (hasDestTicket)
            {
                int? discoveredDestinationTable = await db.Tickets
                    .AsNoTracking()
                    .Where(t => t.Id == request.DestinationTicketId!.Value)
                    .Select(t => (int?)t.TableId)
                    .FirstOrDefaultAsync(ct);
                if (!discoveredDestinationTable.HasValue)
                    return Result.Failure<Response>(TicketErrors.NotFound);
                destinationPhysicalTableId = discoveredDestinationTable.Value;
            }
            else
            {
                destinationPhysicalTableId = request.DestinationTableId!.Value;
            }

            List<int> sourceTableIds = mode == TicketTableMode.Restaurant
                ? await db.TicketTableAssignments
                    .AsNoTracking()
                    .Where(x => x.TicketId == request.SourceTicketId)
                    .Select(x => x.TableId)
                    .ToListAsync(ct)
                : [sourceDiscovery.TableId];
            // Phiếu tách không có TicketTableAssignment nào (bàn của nó chỉ đến từ Ticket.TableId).
            // Không fallback ở đây thì tập "expected" rỗng còn TicketTableOwnershipLockSet lại tự
            // fallback ra bàn hiện tại cho "current" → luôn lệch, luôn báo TableOwnershipChanged.
            if (sourceTableIds.Count == 0) sourceTableIds.Add(sourceDiscovery.TableId);
            int[] affectedTableIds = sourceTableIds
                .Append(destinationPhysicalTableId)
                .Distinct()
                .Order()
                .ToArray();

            foreach (int tableId in new[] { sourceDiscovery.TableId, destinationPhysicalTableId }
                         .Distinct()
                         .Order())
            {
                Result held = await guard.EnsureHeldAsync(tableId, staffId, ct);
                if (held.IsFailure) return Result.Failure<Response>(held.Error);
            }

            await rowLock.LockAsync(affectedTableIds, ct);

            Ticket? source = await db.Tickets.FirstOrDefaultAsync(t => t.Id == request.SourceTicketId, ct);
            if (source is null) return Result.Failure<Response>(TicketErrors.NotFound);
            if (source.Status != TicketStatus.Open) return Result.Failure<Response>(TicketErrors.NotOpen);
            if (!await TicketTableOwnershipLockSet.StillMatchesAsync(
                    db, source.Id, sourceDiscovery.TableId, sourceTableIds, ct))
            {
                return Result.Failure<Response>(TicketErrors.TableOwnershipChanged);
            }

            if (mode == TicketTableMode.Restaurant)
            {
                if (!request.MovedGuestCount.HasValue)
                    return Result.Failure<Response>(TicketErrors.SplitMovedGuestCountRequired);
                if (request.MovedGuestCount.Value <= 0
                    || request.MovedGuestCount.Value >= source.GuestCount)
                    return Result.Failure<Response>(TicketErrors.SplitMovedGuestCountInvalid);
            }

            // Cash Drawer Ss OPEN
            bool drawerOpen = await db.CashDrawerSessions
                .AnyAsync(d => d.CounterId == source.CounterId && d.Status == CashDrawerStatus.Open, ct);
            if (!drawerOpen) return Result.Failure<Response>(TicketErrors.NoOpenCashDrawer);

            // Not PENDING payment on source
            bool srcPending = await db.TicketPaymentDetails
                .AnyAsync(p => p.TicketId == source.Id && p.Status == TicketPaymentStatus.Pending, ct);
            if (srcPending) return Result.Failure<Response>(PaymentErrors.PendingPaymentExists);

            // Must not have any PAID amount on source (otherwise split will lose money)
            if (source.PaidAmount > 0)
                return Result.Failure<Response>(TicketErrors.SplitSourcePaid);

            // Chỉ cho tách khi MỌI món (non-cancelled) trên phiếu nguồn đã DONE.
            bool hasUndoneItem = await db.OrderItems.AnyAsync(
                oi => oi.TicketId == source.Id
                      && oi.Status != OrderItemStatus.Done
                      && oi.Status != OrderItemStatus.Cancelled, ct);
            if (hasUndoneItem)
                return Result.Failure<Response>(TicketErrors.SplitItemsNotAllDone);

            // Validate split items: must exist on source, not cancelled, quantity > 0, move quantity ≤ current quantity
            var requestedIds = moveById.Keys.ToList();
            var items = await db.OrderItems
                .Include(oi => oi.Details)
                .Where(oi => requestedIds.Contains(oi.Id))
                .ToListAsync(ct);

            if (items.Count != requestedIds.Count)
                return Result.Failure<Response>(TicketErrors.SplitItemInvalid);

            // Hoàn trả không sửa dòng gốc — nó là dòng riêng, số lượng âm, trỏ về gốc qua
            // OriginalOrderItemId. Số lượng tách được là số RÒNG (gốc trừ đã trả); tính theo số
            // thô sẽ cho tách cả phần khách đã trả lại.
            List<OrderItem> refundLines = await db.OrderItems
                .Where(o => o.TicketId == source.Id
                            && o.OriginalOrderItemId != null
                            && requestedIds.Contains(o.OriginalOrderItemId.Value)
                            && o.Status != OrderItemStatus.Cancelled)
                .ToListAsync(ct);
            Dictionary<long, decimal> refundedByItemId = refundLines
                .GroupBy(o => o.OriginalOrderItemId!.Value)
                .ToDictionary(g => g.Key, g => -g.Sum(o => o.Quantity));
            var netById = new Dictionary<long, decimal>();

            // Hoàn trả còn ở dạng CartItem DRAFT (chưa gửi bếp) cũng trỏ về dòng gốc. Tách lúc này
            // sẽ đẩy dòng gốc sang phiếu mới và bỏ lại draft mồ côi ở phiếu nguồn — gửi draft đó
            // sau sẽ sinh dòng âm cho món không còn nằm ở đấy.
            bool hasPendingRefund = await db.CartItems
                .Join(db.Orders, ci => ci.OrderId, o => o.Id, (ci, o) => new { ci, o })
                .AnyAsync(x => x.o.TicketId == source.Id
                               && x.o.Status == OrderStatus.Draft
                               && x.ci.OriginalOrderItemId != null
                               && requestedIds.Contains(x.ci.OriginalOrderItemId.Value), ct);
            if (hasPendingRefund)
                return Result.Failure<Response>(TicketErrors.SplitItemHasPendingRefund);

            foreach (var oi in items)
            {
                if (oi.TicketId != source.Id
                    || oi.Status == OrderItemStatus.Cancelled
                    || oi.Quantity <= 0
                    || oi.OriginalOrderItemId is not null)
                    return Result.Failure<Response>(TicketErrors.SplitItemInvalid);

                decimal net = oi.Quantity - refundedByItemId.GetValueOrDefault(oi.Id);
                netById[oi.Id] = net;
                if (net <= 0)
                    return Result.Failure<Response>(TicketErrors.SplitItemFullyRefunded);
                if (moveById[oi.Id] > net)
                    return Result.Failure<Response>(TicketErrors.SplitQuantityExceeds);
            }

            // Open destination ticket (existing or new) and validate: OPEN, same area, no PENDING payment, not held by other staff
            Ticket dest;
            bool destCreated = false;
            if (mode == TicketTableMode.Restaurant)
            {
                int targetTableId = request.DestinationTableId!.Value;
                var tableInfo = await db.Tables
                    .AsNoTracking()
                    .Where(t => t.Id == targetTableId && t.IsActive)
                    .Select(t => new
                    {
                        t.Id, t.AreaId, t.Area.CounterId,
                        t.Area.ServiceChargePercent, t.Area.ServiceChargeVatPercent
                    })
                    .FirstOrDefaultAsync(ct);
                if (tableInfo is null) return Result.Failure<Response>(TableErrors.NotFound);
                if (tableInfo.AreaId != source.AreaId)
                    return Result.Failure<Response>(TicketErrors.SplitDifferentArea);

                List<TicketTableAssignment> targetAssignments = await db.TicketTableAssignments
                    .Where(x => x.TableId == targetTableId)
                    .ToListAsync(ct);
                TicketTableAssignment? sourceTarget = targetAssignments
                    .FirstOrDefault(x => x.TicketId == source.Id);
                // Bàn đích là bàn chính của chính phiếu nguồn → tách tại chỗ: phiếu mới ở lại
                // đúng bàn này và KHÔNG nhận quyền sở hữu bàn.
                bool splitInPlace = sourceTarget?.IsPrimary == true;
                if (!splitInPlace && sourceTarget is null && targetAssignments.Count > 0)
                    return Result.Failure<Response>(TicketTableErrors.TargetOccupied);

                if (sourceTarget is null)
                {
                    Result holdAllowed = await reservationHoldGuard.EnsureOwnershipIncreaseAllowedAsync(
                        targetTableId,
                        consumingReservationId: null,
                        ct);
                    if (holdAllowed.IsFailure) return Result.Failure<Response>(holdAllowed.Error);
                }

                var drawer = await db.CashDrawerSessions
                    .Where(d => d.CounterId == tableInfo.CounterId && d.Status == CashDrawerStatus.Open)
                    .Select(d => new { d.Id, d.ShiftId })
                    .FirstOrDefaultAsync(ct);
                if (drawer is null) return Result.Failure<Response>(TicketErrors.NoOpenCashDrawer);

                short movedGuests = request.MovedGuestCount!.Value;
                dest = new Ticket
                {
                    Code = "TK-PENDING",
                    TableId = tableInfo.Id,
                    AreaId = tableInfo.AreaId,
                    CounterId = tableInfo.CounterId,
                    CashDrawerSessionId = drawer.Id,
                    ShiftId = drawer.ShiftId,
                    GuestCount = movedGuests,
                    WaiterStaffId = staffId,
                    SplitFromTicketId = splitInPlace ? source.Id : null,
                    Status = TicketStatus.Open,
                    OpenedAt = now,
                    ServiceChargePercent = tableInfo.ServiceChargePercent,
                    ServiceChargeVatPercent = tableInfo.ServiceChargeVatPercent,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                source.GuestCount -= movedGuests;
                source.UpdatedAt = now;
                db.Tickets.Add(dest);
                await db.SaveChangesAsync(ct);
                dest.Code = $"TK-{now:yyyyMMdd}-{dest.Id}";
                destCreated = true;

                if (!splitInPlace)
                {
                    // Bàn đích rời phiếu nguồn (nếu đang là bàn phụ) và về tay phiếu mới.
                    if (sourceTarget is not null)
                        db.TicketTableAssignments.Remove(sourceTarget);
                    db.TicketTableAssignments.Add(new TicketTableAssignment
                    {
                        TicketId = dest.Id,
                        TableId = tableInfo.Id,
                        IsPrimary = true,
                        AssignedAt = now
                    });
                }

                Table destTableRow = await db.Tables.FirstAsync(t => t.Id == tableInfo.Id, ct);
                destTableRow.Status = TableStatus.Occupied;
                destTableRow.UpdatedAt = now;
            }
            else if (hasDestTicket)
            {
                Ticket? existingDest = await db.Tickets
                    .FirstOrDefaultAsync(t => t.Id == request.DestinationTicketId!.Value, ct);
                if (existingDest is null) return Result.Failure<Response>(TicketErrors.NotFound);
                if (existingDest.TableId != destinationPhysicalTableId)
                    return Result.Failure<Response>(TicketErrors.TableOwnershipChanged);
                if (existingDest.Id == source.Id) return Result.Failure<Response>(TicketErrors.SplitSameTicket);
                if (existingDest.Status != TicketStatus.Open) return Result.Failure<Response>(TicketErrors.NotOpen);
                if (existingDest.AreaId != source.AreaId) return Result.Failure<Response>(TicketErrors.SplitDifferentArea);

                bool destPending = await db.TicketPaymentDetails
                    .AnyAsync(p => p.TicketId == existingDest.Id && p.Status == TicketPaymentStatus.Pending, ct);
                if (destPending) return Result.Failure<Response>(PaymentErrors.PendingPaymentExists);

                string? destHolder = await OtherHolderAsync(existingDest.TableId);
                if (destHolder is not null)
                    return Result.Failure<Response>(TableLockErrors.HeldByOther(destHolder));

                dest = existingDest;
            }
            else
            {
                var tableInfo = await db.Tables
                    .Where(t => t.Id == request.DestinationTableId!.Value && t.IsActive)
                    .Select(t => new
                    {
                        t.Id, t.AreaId, t.Area.CounterId,
                        t.Area.ServiceChargePercent, t.Area.ServiceChargeVatPercent
                    })
                    .FirstOrDefaultAsync(ct);
                if (tableInfo is null) return Result.Failure<Response>(TableErrors.NotFound);
                if (tableInfo.AreaId != source.AreaId) return Result.Failure<Response>(TicketErrors.SplitDifferentArea);
                string? destTableHolder = await OtherHolderAsync(tableInfo.Id);
                if (destTableHolder is not null)
                    return Result.Failure<Response>(TableLockErrors.HeldByOther(destTableHolder));

                var drawer = await db.CashDrawerSessions
                    .Where(d => d.CounterId == tableInfo.CounterId && d.Status == CashDrawerStatus.Open)
                    .Select(d => new { d.Id, d.ShiftId })
                    .FirstOrDefaultAsync(ct);
                if (drawer is null) return Result.Failure<Response>(TicketErrors.NoOpenCashDrawer);

                Result holdAllowed = await reservationHoldGuard.EnsureOwnershipIncreaseAllowedAsync(
                    tableInfo.Id,
                    consumingReservationId: null,
                    ct);
                if (holdAllowed.IsFailure) return Result.Failure<Response>(holdAllowed.Error);

                // Create new ticket on destination table (OPEN, no payment yet)
                dest = new Ticket
                {
                    Code = "TK-PENDING", // thay bằng TK-{date}-{id} sau lần save đầu
                    TableId = tableInfo.Id,
                    AreaId = tableInfo.AreaId,
                    CounterId = tableInfo.CounterId,
                    CashDrawerSessionId = drawer.Id,
                    ShiftId = drawer.ShiftId,
                    GuestCount = request.GuestCount is > 0 ? request.GuestCount.Value : (short)1,
                    WaiterStaffId = staffId,
                    Status = TicketStatus.Open,
                    OpenedAt = now,
                    ServiceChargePercent = tableInfo.ServiceChargePercent,
                    ServiceChargeVatPercent = tableInfo.ServiceChargeVatPercent,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                db.Tickets.Add(dest);
                await db.SaveChangesAsync(ct); // cần dest.Id để sinh mã (an toàn: đã qua hết validation)
                dest.Code = $"TK-{now:yyyyMMdd}-{dest.Id}";
                destCreated = true;

                db.TicketTableAssignments.Add(new TicketTableAssignment
                {
                    TicketId = dest.Id,
                    TableId = tableInfo.Id,
                    IsPrimary = true,
                    AssignedAt = now
                });

                Table destTableRow = await db.Tables.FirstAsync(t => t.Id == tableInfo.Id, ct);
                destTableRow.Status = TableStatus.Occupied;
                destTableRow.UpdatedAt = now;
            }

            // Chỉ đợt của dòng gốc bị ảnh hưởng. Dòng hoàn trả KHÔNG rời phiếu nguồn (xem vòng tách
            // bên dưới), nên đợt chứa nó không đổi.
            var affectedSourceOrderIds = items.Select(i => i.OrderId).Distinct().ToList();

            // Create a separate order on the destination ticket to contain the item being transferred
            short maxDestOrderNo = await db.Orders
                .Where(o => o.TicketId == dest.Id)
                .Select(o => (short?)o.OrderNumber).MaxAsync(ct) ?? (short)0;

            var splitOrder = new Order
            {
                Ticket = dest,
                OrderNumber = (short)(maxDestOrderNo + 1),
                Status = OrderStatus.Sent, // sẽ roll-up theo trạng thái món bên dưới
                SentAt = now,
                CreatedByStaffId = staffId,
                Notes = $"Tách từ hoá đơn {source.Code}",
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Orders.Add(splitOrder);

            var movedStatuses = new List<string>();
            foreach (var oi in items)
            {
                decimal m = moveById[oi.Id];
                string movedStatus = oi.Status; // chốt trước khi dòng nguồn có thể bị huỷ bên dưới
                movedStatuses.Add(movedStatus);

                // Phiếu đích LUÔN nhận một dòng MỚI mang đúng số lượng tách, không bao giờ nhận
                // chính dòng gốc — và dòng hoàn trả thì không bao giờ rời phiếu nguồn.
                //
                // Trước đây khi tách hết phần ròng, code dời nguyên dòng gốc kèm cả dòng âm sang
                // phiếu đích. Tiền vẫn đúng (ròng bằng nhau) nhưng hồ sơ thì sai hai đầu: phiếu
                // đích mọc ra một lần trả hàng chưa từng xảy ra với nó, còn phiếu nguồn mất sạch
                // dấu vết đã gọi món — cả đợt gửi bếp lẫn đợt trả đều rỗng rồi bị đánh DELETED.
                //
                // Số lượng ở nguồn trừ theo số THÔ: gửi 6, trả −3, tách 3 → dòng gốc còn 3 và dòng
                // −3 nằm yên, phiếu nguồn ròng 0. Validate ở trên đã chặn m > ròng nên hiệu không
                // bao giờ âm; nó chỉ chạm 0 khi không có hoàn trả và tách trọn vẹn.
                if (m >= oi.Quantity)
                {
                    // Tách trọn cả dòng — chỉ xảy ra khi không có hoàn trả, vì validate đã chặn
                    // m > ròng. Giữ NGUYÊN số lượng và chỉ lật trạng thái, đúng hình dạng mà
                    // CancelOrderItem dùng cho full-line cancel (:91-99). Rút số lượng về 0 sẽ đẻ
                    // ra dòng CANCELLED mang SL 0, phá bất biến "dòng CANCELLED luôn mang SL dương"
                    // mà phần còn lại của hệ thống dựa vào — FE gom dòng huỷ theo TỔNG số lượng
                    // nên một dòng SL 0 biến mất khỏi màn hình, đúng cái mà việc giữ dòng lại
                    // nhằm tránh.
                    oi.Status = OrderItemStatus.Cancelled;
                    oi.CancelledAt = now;
                    oi.CancelledByStaffId = staffId;
                    oi.CancellationNote = $"Tách toàn bộ sang hoá đơn {dest.Code}";
                }
                else
                {
                    oi.Quantity -= m;
                }
                oi.UpdatedAt = now;

                var copy = new OrderItem
                {
                    Order = splitOrder,
                    Ticket = dest,
                    ItemId = oi.ItemId,
                    ItemCode = oi.ItemCode,
                    ItemName = oi.ItemName,
                    UomId = oi.UomId,
                    UomCode = oi.UomCode,
                    UomName = oi.UomName,
                    Quantity = m,
                    UnitPrice = oi.UnitPrice,
                    ChoicePricePerUnit = oi.ChoicePricePerUnit,
                    VatPercent = oi.VatPercent,
                    ServiceChargePercent = oi.ServiceChargePercent,
                    ServiceChargeVatPercent = oi.ServiceChargeVatPercent,
                    LineDiscountPercent = oi.LineDiscountPercent,
                    TicketDiscountPercent = oi.TicketDiscountPercent,
                    KitchenStationId = oi.KitchenStationId,
                    Status = movedStatus,
                    SentAt = oi.SentAt,
                    StartCookAt = oi.StartCookAt,
                    ReadyAt = oi.ReadyAt,
                    DoneAt = oi.DoneAt,
                    Notes = oi.Notes,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                db.OrderItems.Add(copy);

                foreach (var d in oi.Details)
                {
                    db.OrderItemDetails.Add(new OrderItemDetail
                    {
                        OrderItem = copy,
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

            // Roll-up trạng thái đợt nhận theo trạng thái món đã tách.
            splitOrder.Status = RollupOrderStatus(movedStatuses);

            await db.SaveChangesAsync(ct); // commit moves

            // Update the status of affected source batches:
            //  - No active items left → DELETED
            //  - Active items remaining → Roll up based on the status of remaining items (to avoid being stuck in legacy PROCESSING/SENT status)
            foreach (long oid in affectedSourceOrderIds)
            {
                var remainingStatuses = await db.OrderItems
                    .Where(oi => oi.OrderId == oid && oi.TicketId == source.Id
                                 && oi.Status != OrderItemStatus.Cancelled)
                    .Select(oi => oi.Status)
                    .ToListAsync(ct);

                Order srcOrder = await db.Orders.FirstAsync(o => o.Id == oid, ct);
                if (srcOrder.Status == OrderStatus.Deleted) continue;

                srcOrder.Status = remainingStatuses.Count == 0
                    ? OrderStatus.Deleted
                    : RollupOrderStatus(remainingStatuses);
                srcOrder.UpdatedAt = now;
            }

            // Recalculate total (payments do not move — items only)
            await ticketRecompute.RecomputeAsync(dest.Id, ct);
            await refreshPayments.RefreshAsync(dest.Id, ct);
            await ticketRecompute.RecomputeAsync(source.Id, ct);
            await refreshPayments.RefreshAsync(source.Id, ct);

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = source.Id,
                Action = "SPLIT",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Split {items.Count} item(s) from {source.Code} → {dest.Code}"
                          + (destCreated ? " (new ticket)" : ""),
            });

            // Không bắt DbUpdateConcurrencyException ở đây: để exception lan ra cho
            // TransactionPipelineBehavior rollback toàn bộ (không để lại dữ liệu nửa vời).
            await db.SaveChangesAsync(ct);

            await versionService.BumpAsync(VersionScopes.FloorPlan, $"Ticket.Split(src={source.Id},dest={dest.Id})", ct);
            await versionService.BumpAsync(VersionScopes.Kitchen, $"Ticket.Split(src={source.Id},dest={dest.Id})", ct);
            await versionService.BumpAsync(VersionScopes.Pricing, $"Ticket.Split(src={source.Id},dest={dest.Id})", ct);

            return Result.Success(new Response(
                source.Id, dest.Id, dest.Code, destCreated,
                items.Count, (long)source.TotalAmount, (long)dest.TotalAmount));

            async Task<string?> OtherHolderAsync(int tableId)
            {
                if (tableId == source.TableId) return null; // Currently holding the lock on the source table
                int ttl = await config.GetIntAsync(
                    ConfigCodes.TableLockTtlSeconds, ITableOperationGuard.DefaultTtlSeconds, ct);
                DateTime cutoff = now.AddSeconds(-ttl);
                TableLock? l = await db.TableLocks.FirstOrDefaultAsync(x => x.TableId == tableId, ct);
                return l is not null && l.StaffAccountId != staffId && l.LastHeartbeatAt >= cutoff
                    ? l.StaffName
                    : null;
            }
        }

        private static string RollupOrderStatus(IReadOnlyCollection<string> itemStatuses)
        {
            if (itemStatuses.Count == 0) return OrderStatus.Sent;
            if (itemStatuses.All(s => s == OrderItemStatus.Done || s == OrderItemStatus.Cancelled))
                return OrderStatus.Done;
            if (itemStatuses.Any(s => s == OrderItemStatus.Processing || s == OrderItemStatus.Ready))
                return OrderStatus.Processing;
            return OrderStatus.Sent;
        }
    }
}
