using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Printing;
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

namespace Rpom.Application.Cashier.CloseTicket;
public static class CloseTicket
{
    public sealed record Command(long TicketId) : ICommand<Response>;

    public sealed record Response(
        long TicketId,
        string Status,
        string TableStatus,
        IReadOnlyList<long> CancelledOrderIds);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.TicketId).GreaterThan(0);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard guard,
        IVersionService versionService,
        IPrintJobEnqueuer printEnqueuer,
        IConfigValueService config,
        ITableRowLockService rowLock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            int staffId = currentStaff.StaffAccountId;

            var discovered = await db.Tickets
                .AsNoTracking()
                .Where(t => t.Id == request.TicketId)
                .Select(t => new { t.TableId, t.Status })
                .FirstOrDefaultAsync(ct);
            if (discovered is null) return Result.Failure<Response>(TicketErrors.NotFound);
            if (discovered.Status != TicketStatus.Open) return Result.Failure<Response>(TicketErrors.NotOpen);

            List<int> discoveredTableIds = await db.TicketTableAssignments
                .AsNoTracking()
                .Where(x => x.TicketId == request.TicketId)
                .Select(x => x.TableId)
                .ToListAsync(ct);
            if (discoveredTableIds.Count == 0)
            {
                discoveredTableIds.Add(discovered.TableId);
            }

            Result held = await guard.EnsureHeldAsync(discovered.TableId, staffId, ct);
            if (held.IsFailure) return Result.Failure<Response>(held.Error);
            await rowLock.LockAsync(discoveredTableIds, ct);

            Ticket? ticket = await db.Tickets.FirstOrDefaultAsync(t => t.Id == request.TicketId, ct);
            if (ticket is null) return Result.Failure<Response>(TicketErrors.NotFound);
            if (ticket.Status != TicketStatus.Open) return Result.Failure<Response>(TicketErrors.NotOpen);
            if (!await TicketTableOwnershipLockSet.StillMatchesAsync(
                    db, ticket.Id, discovered.TableId, discoveredTableIds, ct))
            {
                return Result.Failure<Response>(TicketErrors.TableOwnershipChanged);
            }

            bool drawerOpen = await db.CashDrawerSessions
                .AnyAsync(d => d.CounterId == ticket.CounterId && d.Status == CashDrawerStatus.Open, ct);
            if (!drawerOpen) return Result.Failure<Response>(TicketErrors.NoOpenCashDrawer);

            bool hasPending = await db.TicketPaymentDetails
                .AnyAsync(p => p.TicketId == ticket.Id && p.Status == TicketPaymentStatus.Pending, ct);
            if (hasPending) return Result.Failure<Response>(PaymentErrors.PendingPaymentExists);

            if (ticket.TotalAmount - ticket.PaidAmount > 0)
                return Result.Failure<Response>(TicketErrors.NotFullyPaid);

            // Overpaid — e.g. a discount was applied after the customer already settled in full.
            // Closing here would strand the refund: the obligation only lives in PaidAmount vs
            // TotalAmount, so once the ticket closes nothing records that money is owed back.
            if (ticket.PaidAmount - ticket.TotalAmount > 0)
                return Result.Failure<Response>(TicketErrors.RefundOutstanding);

            var openOrders = await db.Orders
                .Where(o => o.TicketId == ticket.Id
                            && o.Status != OrderStatus.Done
                            && o.Status != OrderStatus.Deleted)
                .ToListAsync(ct);

            // PROCESSING order
            if (openOrders.Any(o => o.Status == OrderStatus.Processing))
                return Result.Failure<Response>(TicketErrors.HasProcessingOrder);

            DateTime now = clock.UtcNow;
            var cancelledOrderIds = new List<long>();

            // DRAFT/SENT order
            var ordersToCancel = openOrders
                .Where(o => o.Status == OrderStatus.Draft || o.Status == OrderStatus.Sent)
                .ToList();

            if (ordersToCancel.Count > 0)
            {
                var cancelOrderIds = ordersToCancel.Select(o => o.Id).ToList();

                var pendingItems = await db.OrderItems
                    .Where(oi => cancelOrderIds.Contains(oi.OrderId) && oi.Status == OrderItemStatus.Pending)
                    .ToListAsync(ct);
                foreach (var oi in pendingItems)
                {
                    oi.Status = OrderItemStatus.Cancelled;
                    oi.CancelledAt = now;
                    oi.CancelledByStaffId = staffId;
                    oi.UpdatedAt = now;
                }

                foreach (var o in ordersToCancel)
                {
                    o.Status = OrderStatus.Deleted;
                    o.UpdatedAt = now;
                    cancelledOrderIds.Add(o.Id);
                }
            }

            ticket.Status = TicketStatus.Closed;
            ticket.ClosedAt = now;
            ticket.UpdatedAt = now;

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);

            var ownedTables = await db.TicketTableAssignments
                .AsNoTracking()
                .Where(x => x.TicketId == ticket.Id)
                .Select(x => new { x.TableId, x.Table.Code, x.IsPrimary })
                .OrderByDescending(x => x.IsPrimary)
                .ThenBy(x => x.TableId)
                .ToListAsync(ct);
            if (ownedTables.Count == 0)
            {
                var legacyPrimary = await db.Tables.AsNoTracking()
                    .Where(x => x.Id == ticket.TableId)
                    .Select(x => new { TableId = x.Id, x.Code, IsPrimary = true })
                    .SingleAsync(ct);
                ownedTables.Add(legacyPrimary);
            }
            var primaryTable = ownedTables.Single(x => x.IsPrimary);

            // Create immutable invoice snapshot
            var itemSums = await db.TicketItemSums
                .Where(ts => ts.TicketId == ticket.Id)
                .OrderBy(ts => ts.DisplayOrder)
                .ToListAsync(ct);

            var invoice = new TicketInvoice
            {
                TicketId = ticket.Id,
                TicketCode = ticket.Code,
                CounterId = ticket.CounterId,
                AreaId = ticket.AreaId,
                ShiftId = ticket.ShiftId,
                TableId = primaryTable.TableId,
                TableCode = primaryTable.Code,
                GuestCount = ticket.GuestCount,
                WaiterStaffId = ticket.WaiterStaffId,
                WaiterName = ticket.WaiterStaff?.FullName,
                ClosedByStaffId = staffId,
                ClosedByName = staff.FullName,
                Subtotal = ticket.Subtotal,
                DiscountAmount = ticket.DiscountAmount,
                DiscountPercent = ticket.DiscountPercent,
                ServiceChargeAmount = ticket.ServiceChargeAmount,
                ServiceChargePercent = ticket.ServiceChargePercent,
                ServiceChargeVatPercent = ticket.ServiceChargeVatPercent,
                VatAmount = ticket.VatAmount,
                TotalAmount = ticket.TotalAmount,
                RoundingAdjustment = ticket.RoundingAdjustment,
                PaidAmount = ticket.PaidAmount,
                RefundAmount = ticket.RefundAmount,
                ChangeAmount = ticket.ChangeAmount,
                OpenedAt = ticket.OpenedAt,
                ClosedAt = now,
                CreatedAt = now,
                Lines = itemSums.Select(ts => new TicketInvoiceLine
                {
                    ItemId = ts.ItemId,
                    ItemCode = ts.ItemCode,
                    ItemName = ts.ItemName,
                    UomCode = ts.UomCode,
                    UomName = ts.UomName,
                    UnitPrice = ts.UnitPrice,
                    ChoicePricePerUnit = ts.ChoicePricePerUnit,
                    Quantity = ts.TotalQuantity,
                    VatPercent = ts.VatPercent,
                    ServiceChargePercent = ts.ServiceChargePercent,
                    ServiceChargeVatPercent = ts.ServiceChargeVatPercent,
                    LineDiscountPercent = ts.LineDiscountPercent,
                    TicketDiscountPercent = ts.TicketDiscountPercent,
                    LineSubtotal = ts.TotalLineSubtotal,
                    TotalDiscount = ts.TotalDiscount,
                    ServiceChargeAmount = ts.TotalServiceCharge,
                    VatItemAmount = ts.TotalVatItem,
                    VatScAmount = ts.TotalVatSc,
                    VatAmount = ts.TotalVat,
                    TotalAmount = ts.TotalAmount,
                    DisplayOrder = ts.DisplayOrder,
                    CreatedAt = now
                }).ToList(),
                Tables = ownedTables.Select(table => new TicketInvoiceTable
                {
                    TableId = table.TableId,
                    TableCode = table.Code,
                    IsPrimary = table.IsPrimary
                }).ToList()
            };
            db.TicketInvoices.Add(invoice);

            List<TicketTableAssignment> liveAssignments = await db.TicketTableAssignments
                .Where(x => x.TicketId == ticket.Id)
                .ToListAsync(ct);
            db.TicketTableAssignments.RemoveRange(liveAssignments);
            TableLock? primaryLock = await db.TableLocks.FirstOrDefaultAsync(x => x.TableId == primaryTable.TableId, ct);
            if (primaryLock is not null)
            {
                db.TableLocks.Remove(primaryLock);
            }

            // Auto-create e-invoice request (máy tính tiền model) when enabled.
            bool einvoiceEnabled = await config.GetBoolAsync(ConfigCodes.EInvoiceEnabled, false, ct);
            if (einvoiceEnabled)
            {
                int delay = await config.GetIntAsync(ConfigCodes.EInvoicePublishDelayMinutes, 5, ct);

                // Copy buyer info from ticket (pre-close) or default to walk-in
                string buyerName = ticket.BuyerCustomerName ?? "Khách lẻ";
                string? buyerTaxCode = ticket.BuyerTaxCode;
                bool isCompany = !string.IsNullOrWhiteSpace(buyerTaxCode);

                db.EInvoices.Add(new EInvoice
                {
                    TicketId = ticket.Id,
                    CustomerName = buyerName,
                    TaxCode = isCompany ? buyerTaxCode : null,
                    Address = ticket.BuyerAddress,
                    Email = ticket.BuyerEmail,
                    PhoneNumber = ticket.BuyerPhoneNumber,
                    Cccd = ticket.BuyerCccd,
                    BuyerType = isCompany ? EInvoiceBuyerType.Company : EInvoiceBuyerType.Individual,
                    Status = EInvoiceStatus.Pending,
                    ScheduledPublishAt = now.AddMinutes(delay),
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            }

            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticket.Id,
                Action = "CLOSE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Ticket closed: {ticket.Code}"
                          + (cancelledOrderIds.Count > 0 ? $" | auto-cancelled orders: {string.Join(", ", cancelledOrderIds)}" : "")
                          + $" | released {ownedTables.Count} table(s)",
            });

            await db.SaveChangesAsync(ct);
            await TicketTableStatusSynchronizer.RefreshAsync(
                db,
                ownedTables.Select(x => x.TableId),
                now,
                ct);
            string tableStatus = await db.Tables.AsNoTracking()
                .Where(x => x.Id == primaryTable.TableId)
                .Select(x => x.Status)
                .SingleAsync(ct);

            // Auto-print final bill if configured.
            bool autoClose = await db.ConfigValues
                .Where(c => c.Code == ConfigCodes.PrintAutoPrintOnClose)
                .Select(c => c.Value)
                .FirstOrDefaultAsync(ct) == "true";
            if (autoClose)
            {
                await printEnqueuer.EnqueueFinalBillAsync(ticket.Id, ticket.CounterId, ct);
                await db.SaveChangesAsync(ct);
            }

            await versionService.BumpAsync(VersionScopes.FloorPlan, $"Ticket.Close(id={ticket.Id})", ct);
            if (cancelledOrderIds.Count > 0)
                await versionService.BumpAsync(VersionScopes.Kitchen, $"Ticket.Close(id={ticket.Id})", ct);

            return Result.Success(new Response(ticket.Id, ticket.Status, tableStatus, cancelledOrderIds));
        }
    }
}
