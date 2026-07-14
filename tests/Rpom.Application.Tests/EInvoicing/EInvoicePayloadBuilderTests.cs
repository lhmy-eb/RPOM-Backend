using FluentAssertions;
using Rpom.Application.EInvoicing;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.Tests.EInvoicing;

public class EInvoicePayloadBuilderTests
{
    private static (EInvoice, TicketInvoice, List<TicketInvoiceLine>) Sample(string? taxCode)
    {
        var einv = new EInvoice
        {
            TicketId = 42, CustomerName = "Nguyễn Văn A",
            TaxCode = taxCode, Address = taxCode is null ? null : "Hà Nội",
            BuyerType = taxCode is null ? EInvoiceBuyerType.Individual : EInvoiceBuyerType.Company,
        };
        var snap = new TicketInvoice
        {
            TicketId = 42, ClosedAt = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            TotalAmount = 129600, VatAmount = 9600, Subtotal = 120000, DiscountAmount = 0,
        };
        var lines = new List<TicketInvoiceLine>
        {
            new() { ItemCode = "HH001", ItemName = "Phở", UomName = "Phần",
                Quantity = 1, UnitPrice = 120000, TotalDiscount = 0,
                LineSubtotal = 120000, VatPercent = 8, VatAmount = 9600,
                TotalAmount = 129600, DisplayOrder = 1 }
        };
        return (einv, snap, lines);
    }

    [Fact]
    public void Company_buyer_maps_legal_name_and_taxcode()
    {
        var (einv, snap, lines) = Sample("0106026495");
        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, series: "1C25MYY", paymentMethod: "TM/CK");
        req.BuyerType.Should().Be(EInvoiceBuyerType.Company);
        req.BuyerLegalName.Should().Be("Nguyễn Văn A");
        req.BuyerTaxCode.Should().Be("0106026495");
        req.BuyerDisplayName.Should().BeNull();
        req.KeyApi.Should().Be("42");
        req.Series.Should().Be("1C25MYY");
    }

    [Fact]
    public void Individual_buyer_maps_display_name_only()
    {
        var (einv, snap, lines) = Sample(null);
        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK");
        req.BuyerType.Should().Be(EInvoiceBuyerType.Individual);
        req.BuyerDisplayName.Should().Be("Nguyễn Văn A");
        req.BuyerLegalName.Should().BeNull();
        req.BuyerTaxCode.Should().BeNull();
    }

    [Fact]
    public void Line_taxrate_maps_vat_percent_to_string_code()
    {
        var (einv, snap, lines) = Sample(null);
        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK");
        req.Lines.Should().HaveCount(1);
        req.Lines[0].TaxRateCode.Should().Be("8");
        req.Lines[0].Ordinal.Should().Be(1);
        req.Lines[0].AmountWithoutVat.Should().Be(120000);
    }

    [Fact]
    public void With_service_charge_amount_without_vat_plus_vat_equals_total_at_both_levels()
    {
        var einv = new EInvoice
        {
            TicketId = 42, CustomerName = "Nguyễn Văn A",
            TaxCode = null, Address = null,
            BuyerType = EInvoiceBuyerType.Individual,
        };
        var snap = new TicketInvoice
        {
            TicketId = 42, ClosedAt = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            Subtotal = 100000, DiscountAmount = 0, ServiceChargeAmount = 5000,
            VatAmount = 8400, TotalAmount = 113400,
        };
        var lines = new List<TicketInvoiceLine>
        {
            new() { ItemCode = "HH001", ItemName = "Phở", UomName = "Phần",
                Quantity = 1, UnitPrice = 100000, TotalDiscount = 0,
                LineSubtotal = 100000, ServiceChargeAmount = 5000, VatPercent = 8, VatAmount = 8400,
                TotalAmount = 113400, DisplayOrder = 1 }
        };

        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, series: "1C25MYY", paymentMethod: "TM/CK");

        (req.Lines[0].AmountWithoutVat + req.Lines[0].VatAmount).Should().Be(req.Lines[0].TotalAmount);
        (req.AmountWithoutVat + req.VatAmount).Should().Be(req.TotalAmount);
    }

    [Fact]
    public void Rounding_mismatch_between_subtotal_and_vat_precision_still_keeps_invariant()
    {
        // Real production row (ticket 77): Subtotal/DiscountAmount round to 2dp, VatAmount/TotalAmount
        // round to 0dp (whole VND) — see RoundingKeys.Defaults. Forward-computing
        // AmountWithoutVat = Subtotal - Discount + SC breaks by 1 VND against the rounded Total/Vat.
        var einv = new EInvoice
        {
            TicketId = 77, CustomerName = "Nguyễn Văn A",
            TaxCode = null, Address = null,
            BuyerType = EInvoiceBuyerType.Individual,
        };
        var snap = new TicketInvoice
        {
            TicketId = 77, ClosedAt = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            Subtotal = 2554000m, DiscountAmount = 100000m, ServiceChargeAmount = 0m,
            VatAmount = 196320m, TotalAmount = 2650321m,
        };
        var lines = new List<TicketInvoiceLine>
        {
            new() { ItemCode = "HH001", ItemName = "Phở", UomName = "Phần",
                Quantity = 1, UnitPrice = 2554000m, TotalDiscount = 100000m,
                LineSubtotal = 2554000m, ServiceChargeAmount = 0m, VatPercent = 8, VatAmount = 196320m,
                TotalAmount = 2650321m, DisplayOrder = 1 }
        };

        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, series: "1C25MYY", paymentMethod: "TM/CK");

        (req.AmountWithoutVat + req.VatAmount).Should().Be(req.TotalAmount);
        (req.Lines[0].AmountWithoutVat + req.Lines[0].VatAmount).Should().Be(req.Lines[0].TotalAmount);
    }
}
