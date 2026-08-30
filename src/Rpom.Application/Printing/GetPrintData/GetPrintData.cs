using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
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

    public sealed record TicketInfo(string Code, string TableCode, string AreaName,
        short GuestCount, DateTime? OpenedAt, string? WaiterName, decimal Subtotal,
        decimal DiscountAmount, decimal ServiceChargeAmount, decimal VatAmount,
        decimal TotalAmount, decimal RoundingAdjustment, decimal PaidAmount,
        decimal ChangeAmount);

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
                ChangeAmount: 0m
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
                ChangeAmount: ticket.ChangeAmount
            );

            var items = await db.TicketItemSums
                .AsNoTracking()
                .Where(s => s.TicketId == ticket.Id)
                .OrderBy(s => s.DisplayOrder)
                .Select(s => new ItemLine(
                    ItemName: s.ItemName,
                    Quantity: s.TotalQuantity,
                    UomCode: s.UomCode,
                    UnitPrice: s.UnitPrice,
                    TotalAmount: s.TotalAmount,
                    DiscountAmount: s.TotalDiscount,
                    LineDiscountPercent: s.LineDiscountPercent,
                    TicketDiscountPercent: s.TicketDiscountPercent,
                    VatPercent: s.VatPercent,
                    VatAmount: s.TotalVat,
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
                ChangeAmount: invoice.ChangeAmount
            );

            var items = await db.TicketInvoiceLines
                .AsNoTracking()
                .Where(l => l.TicketInvoiceId == invoice.Id)
                .OrderBy(l => l.DisplayOrder)
                .Select(l => new ItemLine(
                    ItemName: l.ItemName,
                    Quantity: l.Quantity,
                    UomCode: l.UomCode,
                    UnitPrice: l.UnitPrice,
                    TotalAmount: l.TotalAmount,
                    DiscountAmount: l.TotalDiscount,
                    LineDiscountPercent: l.LineDiscountPercent,
                    TicketDiscountPercent: l.TicketDiscountPercent,
                    VatPercent: l.VatPercent,
                    VatAmount: l.VatAmount,
                    DisplayOrder: l.DisplayOrder,
                    SetMenuName: (string?)null,
                    Notes: (string?)null
                ))
                .ToListAsync(ct);

            var payments = await db.TicketPaymentDetails
                .AsNoTracking()
                .Where(p => p.TicketId == entityId && p.Status == TicketPaymentStatus.Success)
                .Include(p => p.PaymentMethod)
                .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
                .Select(p => new PaymentLine(
                    MethodName: p.PaymentMethod.Name,
                    Amount: p.Amount
                ))
                .ToListAsync(ct);

            return Result.Success(new Response(
                Shop: shop,
                Order: null,
                Ticket: ticketInfo,
                Items: items,
                Payments: payments
            ));
        }
    }
}
