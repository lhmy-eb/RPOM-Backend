using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Billing.DocumentProjection;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.Printing.GetPrintData;

public static class GetPrintData
{
    public sealed record Query(string PrintType, string EntityType, long EntityId)
        : IQuery<Response>;

    public sealed record Response(
        Shop Shop,
        OrderInfo? Order,
        TicketInfo? Ticket,
        IReadOnlyList<ItemLine>? Items,
        IReadOnlyList<PaymentLine>? Payments
    );

    public sealed record Shop(string Name, string? Address, string? Phone, string? TaxCode);

    public sealed record OrderInfo(short OrderNumber, DateTime? SentAt, string TicketCode,
        string TableCode, string AreaName);

    public sealed record ItemLine(string ItemName, decimal Quantity, string? UomCode,
        decimal UnitPrice, decimal TotalAmount, decimal DiscountAmount,
        decimal LineDiscountPercent, decimal TicketDiscountPercent,
        decimal VatPercent, decimal VatAmount, int DisplayOrder, string? SetMenuName,
        string? Notes);

    /// <param name="PaidAmount">Net collected — Σ every SUCCESS payment row. On a closed
    ///     ticket this always equals TotalAmount, so the receipt does not print it.</param>
    /// <param name="TenderedAmount">What the customer actually handed over — Σ the positive
    ///     payment rows only. Exceeds TotalAmount whenever money went back.</param>
    /// <param name="ChangeAmount">Change from an over-tender: the negative rows that hang off a
    ///     tender row. NOT the aggregate Ticket.ChangeAmount, which also folds in refunds.</param>
    /// <param name="RefundedAmount">Money returned after the bill had already been settled — a
    ///     post-payment discount or a returned dish. Standalone negative rows (no parent).</param>
    public sealed record TicketInfo(string Code, string TableCode, string AreaName,
        short GuestCount, DateTime? OpenedAt, string? WaiterName, decimal Subtotal,
        decimal DiscountAmount, decimal ServiceChargeAmount, decimal VatAmount,
        decimal TotalAmount, decimal RoundingAdjustment, decimal PaidAmount,
        decimal TenderedAmount, decimal ChangeAmount, decimal RefundedAmount);

    public sealed record PaymentLine(string MethodName, decimal Amount);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query q, CancellationToken ct)
        {
            var shop = await LoadShopAsync(ct);

            if (q.PrintType == PrintType.Bep)
                return await HandleBepAsync(q.EntityType, q.EntityId, shop, ct);

            if (q.PrintType == PrintType.KiemMon)
                return await HandleKiemMonAsync(q.EntityType, q.EntityId, shop, ct);

            if (q.PrintType == PrintType.TamTinh)
                return await HandleProvisionalBillAsync(q.EntityType, q.EntityId, shop, ct);

            if (q.PrintType == PrintType.KetThuc)
                return await HandleFinalBillAsync(q.EntityType, q.EntityId, shop, ct);

            return Result.Failure<Response>(PrintJobErrors.InvalidPrintType);
        }

        private async Task<Shop> LoadShopAsync(CancellationToken ct)
        {
            var configs = await db.ConfigValues
                .AsNoTracking()
                .Where(cv => cv.Code == "restaurant.name"
                          || cv.Code == "restaurant.address"
                          || cv.Code == "restaurant.phone"
                          || cv.Code == "restaurant.tax_code")
                .ToListAsync(ct);

            return new Shop(
                Name: configs.FirstOrDefault(c => c.Code == "restaurant.name")?.Value ?? "",
                Address: configs.FirstOrDefault(c => c.Code == "restaurant.address")?.Value,
                Phone: configs.FirstOrDefault(c => c.Code == "restaurant.phone")?.Value,
                TaxCode: configs.FirstOrDefault(c => c.Code == "restaurant.tax_code")?.Value
            );
        }

        private async Task<Result<Response>> HandleBepAsync(
            string entityType, long entityId, Shop shop, CancellationToken ct)
        {
            if (entityType == PrintEntityType.OrderItem)
            {
                var oi = await db.OrderItems
                    .AsNoTracking()
                    .Include(x => x.Order)
                        .ThenInclude(o => o.Ticket)
                            .ThenInclude(t => t.Table)
                    .Include(x => x.Order)
                        .ThenInclude(o => o.Ticket)
                            .ThenInclude(t => t.Area)
                    .FirstOrDefaultAsync(x => x.Id == entityId, ct);

                if (oi is null)
                    return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

                var ticket = oi.Order.Ticket;
                var orderInfo = new OrderInfo(
                    OrderNumber: oi.Order.OrderNumber,
                    SentAt: oi.Order.SentAt,
                    TicketCode: ticket.Code,
                    TableCode: ticket.Table.Code,
                    AreaName: ticket.Area.Name
                );

                var items = new[]
                {
                    new ItemLine(
                        ItemName: oi.ItemName,
                        Quantity: oi.Quantity,
                        UomCode: oi.UomCode,
                        UnitPrice: 0,
                        TotalAmount: 0,
                        DiscountAmount: 0m,
                        LineDiscountPercent: 0m,
                        TicketDiscountPercent: 0m,
                        VatPercent: 0m,
                        VatAmount: 0m,
                        DisplayOrder: 0,
                        SetMenuName: null,
                        Notes: oi.Notes
                    )
                };

                return Result.Success(new Response(
                    Shop: shop,
                    Order: orderInfo,
                    Ticket: null,
                    Items: items,
                    Payments: null
                ));
            }

            if (entityType == PrintEntityType.OrderItemDetail)
            {
                var detail = await db.OrderItemDetails
                    .AsNoTracking()
                    .Include(d => d.OrderItem)
                        .ThenInclude(oi => oi.Order)
                            .ThenInclude(o => o.Ticket)
                                .ThenInclude(t => t.Table)
                    .Include(d => d.OrderItem)
                        .ThenInclude(oi => oi.Order)
                            .ThenInclude(o => o.Ticket)
                                .ThenInclude(t => t.Area)
                    .FirstOrDefaultAsync(d => d.Id == entityId, ct);

                if (detail is null)
                    return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

                var parentOi = detail.OrderItem;
                var ticket = parentOi.Order.Ticket;
                var orderInfo = new OrderInfo(
                    OrderNumber: parentOi.Order.OrderNumber,
                    SentAt: parentOi.Order.SentAt,
                    TicketCode: ticket.Code,
                    TableCode: ticket.Table.Code,
                    AreaName: ticket.Area.Name
                );

                var items = new[]
                {
                    new ItemLine(
                        ItemName: detail.ItemName,
                        Quantity: detail.Quantity,
                        UomCode: parentOi.UomCode,
                        UnitPrice: 0,
                        TotalAmount: 0,
                        DiscountAmount: 0m,
                        LineDiscountPercent: 0m,
                        TicketDiscountPercent: 0m,
                        VatPercent: 0m,
                        VatAmount: 0m,
                        DisplayOrder: 0,
                        SetMenuName: parentOi.ItemName,
                        Notes: detail.Notes
                    )
                };

                return Result.Success(new Response(
                    Shop: shop,
                    Order: orderInfo,
                    Ticket: null,
                    Items: items,
                    Payments: null
                ));
            }

            return Result.Failure<Response>(PrintJobErrors.EntityNotFound);
        }

        private async Task<Result<Response>> HandleKiemMonAsync(
            string entityType, long entityId, Shop shop, CancellationToken ct)
        {
            if (entityType != PrintEntityType.Ticket)
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            var ticket = await db.Tickets
                .AsNoTracking()
                .Include(t => t.Table)
                .Include(t => t.Area)
                .Include(t => t.WaiterStaff)
                .FirstOrDefaultAsync(t => t.Id == entityId, ct);

            if (ticket is null)
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            // Header only — an item-check slip shows no money, so every amount is zero.
            var ticketInfo = new TicketInfo(
                Code: ticket.Code,
                TableCode: ticket.Table.Code,
                AreaName: ticket.Area.Name,
                GuestCount: ticket.GuestCount,
                OpenedAt: ticket.OpenedAt,
                WaiterName: ticket.WaiterStaff?.FullName,
                Subtotal: 0m,
                DiscountAmount: 0m,
                ServiceChargeAmount: 0m,
                VatAmount: 0m,
                TotalAmount: 0m,
                RoundingAdjustment: 0m,
                PaidAmount: 0m,
                TenderedAmount: 0m,
                ChangeAmount: 0m,
                RefundedAmount: 0m
            );

            var items = await db.TicketItemSums
                .AsNoTracking()
                .Where(s => s.TicketId == ticket.Id)
                .OrderBy(s => s.DisplayOrder)
                .Select(s => new ItemLine(
                    ItemName: s.ItemName,
                    Quantity: s.TotalQuantity,
                    UomCode: s.UomCode,
                    UnitPrice: 0m,
                    TotalAmount: 0m,
                    DiscountAmount: 0m,
                    LineDiscountPercent: 0m,
                    TicketDiscountPercent: 0m,
                    VatPercent: 0m,
                    VatAmount: 0m,
                    DisplayOrder: s.DisplayOrder,
                    SetMenuName: (string?)null,
                    Notes: (string?)null
                ))
                .ToListAsync(ct);

            return Result.Success(new Response(
                Shop: shop,
                Order: null,
                Ticket: ticketInfo,
                Items: items,
                Payments: null
            ));
        }

        private async Task<Result<Response>> HandleProvisionalBillAsync(
            string entityType, long entityId, Shop shop, CancellationToken ct)
        {
            if (entityType != PrintEntityType.Ticket)
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            var ticket = await db.Tickets
                .AsNoTracking()
                .Include(t => t.Table)
                .Include(t => t.Area)
                .Include(t => t.WaiterStaff)
                .FirstOrDefaultAsync(t => t.Id == entityId, ct);

            if (ticket is null)
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            var ticketInfo = new TicketInfo(
                Code: ticket.Code,
                TableCode: ticket.Table.Code,
                AreaName: ticket.Area.Name,
                GuestCount: ticket.GuestCount,
                OpenedAt: ticket.OpenedAt,
                WaiterName: ticket.WaiterStaff?.FullName,
                Subtotal: ticket.Subtotal,
                DiscountAmount: ticket.DiscountAmount,
                ServiceChargeAmount: ticket.ServiceChargeAmount,
                VatAmount: ticket.VatAmount,
                TotalAmount: ticket.TotalAmount,
                RoundingAdjustment: ticket.RoundingAdjustment,
                PaidAmount: ticket.PaidAmount,
                // A provisional bill is printed before payment, so it carries no
                // tender/change block — TAM_TINH stops at TỔNG CỘNG.
                TenderedAmount: 0m,
                ChangeAmount: 0m,
                RefundedAmount: 0m
            );

            List<TicketItemSum> itemSums = await db.TicketItemSums
                .AsNoTracking()
                .Where(s => s.TicketId == ticket.Id)
                .OrderBy(s => s.DisplayOrder)
                .ToListAsync(ct);

            Result<BillingDocument> projection = BillingDocumentProjector.Project(
                BillingDocumentSourceFactory.FromTicket(ticket, itemSums));
            if (projection.IsFailure)
                return Result.Failure<Response>(projection.Error);

            List<ItemLine> items = projection.Value.Lines.Select(ToPrintItem).ToList();

            return Result.Success(new Response(
                Shop: shop,
                Order: null,
                Ticket: ticketInfo,
                Items: items,
                Payments: null
            ));
        }

        private async Task<Result<Response>> HandleFinalBillAsync(
            string entityType, long entityId, Shop shop, CancellationToken ct)
        {
            if (entityType != PrintEntityType.Ticket)
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            // The receipt renders the immutable close-time snapshot, never the live
            // rows — so a reprint always matches what the reports show.
            var invoice = await db.TicketInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.TicketId == entityId, ct);

            if (invoice is null)
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            // TicketInvoice snapshots TableCode but only AreaId.
            string areaName = await db.Areas
                .AsNoTracking()
                .Where(a => a.Id == invoice.AreaId)
                .Select(a => a.Name)
                .FirstOrDefaultAsync(ct) ?? "";

            // Ticket.ChangeAmount (and the snapshot copy) is |Σ ALL negative rows|, so it lumps
            // change from an over-tender together with a refund issued after the bill was already
            // settled. Printing that one number as "Tiền thối" reads as nonsense on the refund case
            // — a 6,000,000 bill paid in full, then discounted to 1,000,000, prints "Tiền thối
            // 5,000,000". The rows themselves already tell the two apart: a change row hangs off
            // its tender row via ParentPaymentDetailId, a refund row stands alone.
            var paymentRows = await db.TicketPaymentDetails
                .AsNoTracking()
                .Where(p => p.TicketId == entityId && p.Status == TicketPaymentStatus.Success)
                .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
                .Select(p => new
                {
                    p.Amount,
                    p.ParentPaymentDetailId,
                    MethodName = p.PaymentMethod.Name
                })
                .ToListAsync(ct);

            decimal tenderedAmount = paymentRows
                .Where(p => p.Amount > 0m).Sum(p => p.Amount);
            decimal changeAmount = -paymentRows
                .Where(p => p.Amount < 0m && p.ParentPaymentDetailId is not null).Sum(p => p.Amount);
            decimal refundedAmount = -paymentRows
                .Where(p => p.Amount < 0m && p.ParentPaymentDetailId is null).Sum(p => p.Amount);

            var ticketInfo = new TicketInfo(
                Code: invoice.TicketCode,
                TableCode: invoice.TableCode,
                AreaName: areaName,
                GuestCount: invoice.GuestCount,
                OpenedAt: invoice.OpenedAt,
                WaiterName: invoice.WaiterName,
                Subtotal: invoice.Subtotal,
                DiscountAmount: invoice.DiscountAmount,
                ServiceChargeAmount: invoice.ServiceChargeAmount,
                VatAmount: invoice.VatAmount,
                TotalAmount: invoice.TotalAmount,
                RoundingAdjustment: invoice.RoundingAdjustment,
                PaidAmount: invoice.PaidAmount,
                TenderedAmount: tenderedAmount,
                ChangeAmount: changeAmount,
                RefundedAmount: refundedAmount
            );

            List<TicketInvoiceLine> invoiceLines = await db.TicketInvoiceLines
                .AsNoTracking()
                .Where(l => l.TicketInvoiceId == invoice.Id)
                .OrderBy(l => l.DisplayOrder)
                .ToListAsync(ct);

            Result<BillingDocument> projection = BillingDocumentProjector.Project(
                BillingDocumentSourceFactory.FromInvoice(invoice, invoiceLines));
            if (projection.IsFailure)
                return Result.Failure<Response>(projection.Error);

            List<ItemLine> items = projection.Value.Lines.Select(ToPrintItem).ToList();

            // One line per method carrying what that method NETTED, so the block adds up to
            // TỔNG CỘNG. Listing the rows raw instead printed the change row as if it were a
            // second payment — "Tiền mặt 500,000" above "Tiền mặt -50,000". Methods that net to
            // zero (a tender fully handed back) drop out rather than printing a 0 line.
            var payments = paymentRows
                .GroupBy(p => p.MethodName)
                .Select(g => new PaymentLine(MethodName: g.Key, Amount: g.Sum(p => p.Amount)))
                .Where(line => line.Amount != 0m)
                .ToList();

            return Result.Success(new Response(
                Shop: shop,
                Order: null,
                Ticket: ticketInfo,
                Items: items,
                Payments: payments
            ));
        }

        private static ItemLine ToPrintItem(BillingDocumentLine line) => new(
            ItemName: line.ItemName,
            Quantity: line.Quantity,
            UomCode: line.UomCode,
            UnitPrice: line.UnitPrice,
            TotalAmount: line.TotalAmount,
            DiscountAmount: line.DiscountAmount,
            LineDiscountPercent: line.LineDiscountPercent,
            TicketDiscountPercent: line.TicketDiscountPercent,
            VatPercent: line.VatPercent,
            VatAmount: line.VatAmount,
            DisplayOrder: line.DisplayOrder,
            SetMenuName: null,
            Notes: null);
    }
}
