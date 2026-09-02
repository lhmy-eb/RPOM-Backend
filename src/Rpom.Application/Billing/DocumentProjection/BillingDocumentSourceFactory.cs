using Rpom.Domain.Sales;

namespace Rpom.Application.Billing.DocumentProjection;

public static class BillingDocumentSourceFactory
{
    public static BillingDocumentSource FromTicket(
        Ticket ticket,
        IReadOnlyList<TicketItemSum> lines) =>
        new(
            ticket.TotalAmount,
            ticket.VatAmount,
            ticket.ServiceChargeAmount,
            ticket.ServiceChargeVatPercent,
            lines.Select(x => new BillingDocumentSourceLine(
                x.ItemCode,
                x.ItemName,
                x.UomCode,
                x.UomName,
                x.TotalQuantity,
                x.UnitPrice,
                x.ChoicePricePerUnit,
                x.TotalLineSubtotal,
                x.TotalDiscount,
                x.LineDiscountPercent,
                x.TicketDiscountPercent,
                x.VatPercent,
                x.TotalVatItem,
                x.TotalServiceCharge,
                x.ServiceChargeVatPercent,
                x.TotalVatSc,
                x.TotalVat,
                x.DisplayOrder)).ToList());

    public static BillingDocumentSource FromInvoice(
        TicketInvoice invoice,
        IReadOnlyList<TicketInvoiceLine> lines) =>
        new(
            invoice.TotalAmount,
            invoice.VatAmount,
            invoice.ServiceChargeAmount,
            invoice.ServiceChargeVatPercent,
            lines.Select(x => new BillingDocumentSourceLine(
                x.ItemCode,
                x.ItemName,
                x.UomCode,
                x.UomName,
                x.Quantity,
                x.UnitPrice,
                x.ChoicePricePerUnit,
                x.LineSubtotal,
                x.TotalDiscount,
                x.LineDiscountPercent,
                x.TicketDiscountPercent,
                x.VatPercent,
                x.VatItemAmount,
                x.ServiceChargeAmount,
                x.ServiceChargeVatPercent,
                x.VatScAmount,
                x.VatAmount,
                x.DisplayOrder)).ToList());
}
