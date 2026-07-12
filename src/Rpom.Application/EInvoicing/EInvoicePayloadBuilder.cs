using System.Globalization;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing;

/// <summary>Pure mapping: EInvoice + immutable TicketInvoice snapshot → neutral publish request.
/// Buyer classification: has tax code ⇒ COMPANY (legal name + tax code + address),
/// else INDIVIDUAL (display name only).</summary>
public static class EInvoicePayloadBuilder
{
    public static EInvoicePublishRequest Build(
        EInvoice einvoice,
        TicketInvoice snapshot,
        IReadOnlyList<TicketInvoiceLine> lines,
        string series,
        string paymentMethod)
    {
        bool isCompany = einvoice.BuyerType == EInvoiceBuyerType.Company;

        var mappedLines = lines
            .OrderBy(l => l.DisplayOrder)
            .Select((l, i) => new EInvoiceLineData(
                Ordinal: i + 1,
                ItemCode: l.ItemCode,
                ItemName: l.ItemName,
                UnitName: l.UomName,
                Quantity: l.Quantity,
                UnitPrice: l.UnitPrice,
                DiscountAmount: l.TotalDiscount,
                AmountWithoutVat: l.LineSubtotal - l.TotalDiscount + l.ServiceChargeAmount,
                TaxRateCode: MapTaxRate(l.VatPercent),
                VatAmount: l.VatAmount,
                TotalAmount: l.TotalAmount))
            .ToList();

        return new EInvoicePublishRequest(
            Series: series,
            IssuedDate: DateOnly.FromDateTime(snapshot.ClosedAt),
            PaymentMethodName: paymentMethod,
            BuyerType: einvoice.BuyerType,
            BuyerDisplayName: isCompany ? null : einvoice.CustomerName,
            BuyerLegalName: isCompany ? einvoice.CustomerName : null,
            BuyerTaxCode: isCompany ? einvoice.TaxCode : null,
            BuyerAddress: isCompany ? einvoice.Address : null,
            BuyerEmail: einvoice.Email,
            BuyerPhone: einvoice.PhoneNumber,
            BuyerCccd: einvoice.Cccd,
            AmountWithoutVat: snapshot.Subtotal - snapshot.DiscountAmount + snapshot.ServiceChargeAmount,
            VatAmount: snapshot.VatAmount,
            TotalAmount: snapshot.TotalAmount,
            DiscountAmount: snapshot.DiscountAmount,
            KeyApi: einvoice.TicketId.ToString(CultureInfo.InvariantCulture),
            Lines: mappedLines);
    }

    private static string MapTaxRate(decimal vatPercent) =>
        ((int)Math.Round(vatPercent, MidpointRounding.AwayFromZero))
            .ToString(CultureInfo.InvariantCulture);
}
