using FluentAssertions;
using Rpom.Application.EInvoicing;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.Tests.EInvoicing;

public class EInvoicePayloadBuilderTests
{
    /// <summary>Ngày Việt Nam của ClosedAt trong <see cref="Sample"/> (15/01/2026 00:00 UTC = 07:00 VN).</summary>
    private static readonly DateOnly SaleDate = new(2026, 1, 15);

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
                LineSubtotal = 120000, VatPercent = 8, VatItemAmount = 9600, VatAmount = 9600,
                TotalAmount = 129600, DisplayOrder = 1 }
        };
        return (einv, snap, lines);
    }

    [Fact]
    public void Company_buyer_maps_legal_name_and_taxcode()
    {
        var (einv, snap, lines) = Sample("0106026495");
        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK", SaleDate).Value;
        req.BuyerType.Should().Be(EInvoiceBuyerType.Company);
        req.BuyerLegalName.Should().Be("Nguyễn Văn A");
        req.BuyerTaxCode.Should().Be("0106026495");
        req.BuyerDisplayName.Should().BeNull();
        req.KeyApi.Should().Be(einv.KeyApi);
        req.Series.Should().Be("1C25MYY");
    }

    [Fact]
    public void KeyApi_is_the_persisted_guid_never_the_ticket_id()
    {
        var (einv, snap, lines) = Sample(null);
        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK", SaleDate).Value;

        // Ticket ids restart at 1 in every database while all environments share one MInvoice
        // tenant, so a ticket-derived key collides across databases and MInvoice hands back an
        // invoice issued by another environment instead of creating a new one.
        req.KeyApi.Should().NotBe("42");
        req.KeyApi.Should().Be(einv.KeyApi);
        req.KeyApi.Should().HaveLength(32).And.MatchRegex("^[0-9a-f]{32}$");
    }

    [Fact]
    public void Each_request_gets_its_own_key()
    {
        var (first, _, _) = Sample(null);
        var (second, _, _) = Sample(null);

        second.KeyApi.Should().NotBe(first.KeyApi);
    }

    [Fact]
    public void Individual_buyer_maps_display_name_only()
    {
        var (einv, snap, lines) = Sample(null);
        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK", SaleDate).Value;
        req.BuyerType.Should().Be(EInvoiceBuyerType.Individual);
        req.BuyerDisplayName.Should().Be("Nguyễn Văn A");
        req.BuyerLegalName.Should().BeNull();
        req.BuyerTaxCode.Should().BeNull();
    }

    [Fact]
    public void Line_taxrate_maps_vat_percent_to_string_code()
    {
        var (einv, snap, lines) = Sample(null);
        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK", SaleDate).Value;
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
            ServiceChargeVatPercent = 8, VatAmount = 8400, TotalAmount = 113400,
        };
        var lines = new List<TicketInvoiceLine>
        {
            new() { ItemCode = "HH001", ItemName = "Phở", UomName = "Phần",
                Quantity = 1, UnitPrice = 100000, TotalDiscount = 0,
                LineSubtotal = 100000, ServiceChargeAmount = 5000, VatPercent = 8,
                VatItemAmount = 8000, ServiceChargeVatPercent = 8, VatScAmount = 400, VatAmount = 8400,
                TotalAmount = 113400, DisplayOrder = 1 }
        };

        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK", SaleDate).Value;

        req.Lines.Should().HaveCount(2);
        req.Lines[0].ItemName.Should().Be("Phở");
        req.Lines[0].AmountWithoutVat.Should().Be(100000m);
        req.Lines[0].VatAmount.Should().Be(8000m);
        req.Lines[0].TotalAmount.Should().Be(108000m);
        req.Lines[1].ItemCode.Should().Be("SERVICE_CHARGE");
        req.Lines[1].ItemName.Should().Be("Phí phục vụ");
        req.Lines[1].AmountWithoutVat.Should().Be(5000m);
        req.Lines[1].VatAmount.Should().Be(400m);
        req.Lines[1].TotalAmount.Should().Be(5400m);
        req.Lines.Should().OnlyContain(line =>
            line.AmountWithoutVat + line.VatAmount == line.TotalAmount);
        (req.AmountWithoutVat + req.VatAmount).Should().Be(req.TotalAmount);
    }

    [Fact]
    public void Aggregate_service_charge_vat_is_published_as_one_consistent_line()
    {
        var einvoice = new EInvoice
        {
            TicketId = 42,
            CustomerName = "Khách lẻ",
            BuyerType = EInvoiceBuyerType.Individual
        };
        var snapshot = new TicketInvoice
        {
            TicketId = 42,
            ClosedAt = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            Subtotal = 160_200m,
            ServiceChargeAmount = 8_010m,
            ServiceChargeVatPercent = 8m,
            VatAmount = 641m,
            TotalAmount = 168_851m
        };
        var lines = new List<TicketInvoiceLine>
        {
            new()
            {
                ItemCode = "A", ItemName = "Món A", UomName = "Phần",
                Quantity = 1m, UnitPrice = 80_100m, LineSubtotal = 80_100m,
                ServiceChargeAmount = 4_005m, VatPercent = 0m, VatItemAmount = 0m,
                ServiceChargeVatPercent = 8m, VatScAmount = 320m, VatAmount = 320m,
                TotalAmount = 84_425m, DisplayOrder = 1
            },
            new()
            {
                ItemCode = "B", ItemName = "Món B", UomName = "Phần",
                Quantity = 1m, UnitPrice = 80_100m, LineSubtotal = 80_100m,
                ServiceChargeAmount = 4_005m, VatPercent = 0m, VatItemAmount = 0m,
                ServiceChargeVatPercent = 8m, VatScAmount = 321m, VatAmount = 321m,
                TotalAmount = 84_426m, DisplayOrder = 2
            }
        };

        var request = EInvoicePayloadBuilder.Build(
            einvoice, snapshot, lines, "1C25MYY", "TM/CK", SaleDate).Value;

        var serviceCharge = request.Lines.Single(x => x.ItemCode == "SERVICE_CHARGE");
        serviceCharge.AmountWithoutVat.Should().Be(8_010m);
        serviceCharge.VatAmount.Should().Be(641m);
        serviceCharge.TotalAmount.Should().Be(8_651m);
        request.Lines.Sum(x => x.TotalAmount).Should().Be(request.TotalAmount);
        request.TotalAmount.Should().Be(168_851m);
    }

    [Fact]
    public void Accepted_335502_invoice_keeps_exact_total_with_one_service_charge_line()
    {
        var einv = new EInvoice
        {
            TicketId = 42,
            CustomerName = "Khách lẻ",
            BuyerType = EInvoiceBuyerType.Individual
        };
        var snap = new TicketInvoice
        {
            TicketId = 42,
            ClosedAt = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            Subtotal = 327000m,
            DiscountAmount = 32700m,
            ServiceChargeAmount = 16350m,
            ServiceChargeVatPercent = 8m,
            VatAmount = 24852m,
            TotalAmount = 335502m
        };
        var lines = new List<TicketInvoiceLine>
        {
            InvoiceLine("GA", "Gỏi gà xé phay", 89000m, 8900m, 6408m, 4450m, 356m, 91314m, 1),
            InvoiceLine("TOM", "Gỏi tôm càng", 139000m, 13900m, 10008m, 6950m, 556m, 142614m, 2),
            InvoiceLine("NOM", "Nộm sứa hoa chuối", 99000m, 9900m, 7128m, 4950m, 396m, 101574m, 3)
        };

        var result = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK", SaleDate);

        result.IsSuccess.Should().BeTrue();
        var req = result.Value;
        req.Lines.Should().HaveCount(4);
        req.Lines.Count(x => x.ItemCode == "SERVICE_CHARGE").Should().Be(1);
        req.Lines.Take(3).Sum(x => x.AmountWithoutVat).Should().Be(294300m);
        req.Lines.Take(3).Sum(x => x.VatAmount).Should().Be(23544m);
        req.Lines[3].AmountWithoutVat.Should().Be(16350m);
        req.Lines[3].VatAmount.Should().Be(1308m);
        req.Lines.Sum(x => x.TotalAmount).Should().Be(335502m);
    }

    [Fact]
    public void Choice_price_is_included_in_minvoice_unit_price()
    {
        var einv = new EInvoice
        {
            TicketId = 42,
            CustomerName = "Khách lẻ",
            BuyerType = EInvoiceBuyerType.Individual
        };
        var snap = new TicketInvoice
        {
            TicketId = 42,
            ClosedAt = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            Subtotal = 200m,
            VatAmount = 16m,
            TotalAmount = 216m
        };
        var lines = new List<TicketInvoiceLine>
        {
            new()
            {
                ItemCode = "MON", ItemName = "Món có topping", UomCode = "PHAN", UomName = "Phần",
                Quantity = 2m, UnitPrice = 90m, ChoicePricePerUnit = 10m, LineSubtotal = 200m,
                VatPercent = 8m, VatItemAmount = 16m, VatAmount = 16m,
                TotalAmount = 216m, DisplayOrder = 1
            }
        };

        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK", SaleDate).Value;

        req.Lines.Should().ContainSingle();
        req.Lines[0].Quantity.Should().Be(2m);
        req.Lines[0].UnitPrice.Should().Be(100m);
        req.Lines[0].AmountWithoutVat.Should().Be(200m);
    }

    [Fact]
    public void Header_discount_equals_projected_whole_vnd_line_discounts()
    {
        var einv = new EInvoice
        {
            TicketId = 42,
            CustomerName = "Khách lẻ",
            BuyerType = EInvoiceBuyerType.Individual
        };
        var snap = new TicketInvoice
        {
            TicketId = 42,
            ClosedAt = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            Subtotal = 100m,
            DiscountAmount = .5m,
            VatAmount = 8m,
            TotalAmount = 108m
        };
        var lines = new List<TicketInvoiceLine>
        {
            new()
            {
                ItemCode = "MON", ItemName = "Món", UomCode = "PHAN", UomName = "Phần",
                Quantity = 1m, UnitPrice = 100m, LineSubtotal = 100m, TotalDiscount = .5m,
                VatPercent = 8m, VatItemAmount = 8m, VatAmount = 8m,
                TotalAmount = 108m, DisplayOrder = 1
            }
        };

        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK", SaleDate).Value;

        req.DiscountAmount.Should().Be(0m);
        req.DiscountAmount.Should().Be(req.Lines.Sum(x => x.DiscountAmount));
        req.AmountWithoutVat.Should().Be(req.Lines.Sum(x => x.AmountWithoutVat));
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
                LineSubtotal = 2554000m, ServiceChargeAmount = 0m, VatPercent = 8,
                VatItemAmount = 196320m, VatAmount = 196320m,
                TotalAmount = 2650321m, DisplayOrder = 1 }
        };

        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK", SaleDate).Value;

        (req.AmountWithoutVat + req.VatAmount).Should().Be(req.TotalAmount);
        (req.Lines[0].AmountWithoutVat + req.Lines[0].VatAmount).Should().Be(req.Lines[0].TotalAmount);
    }

    private static TicketInvoiceLine InvoiceLine(
        string itemCode,
        string itemName,
        decimal subtotal,
        decimal discount,
        decimal vatItem,
        decimal serviceCharge,
        decimal vatSc,
        decimal total,
        int order) =>
        new()
        {
            ItemCode = itemCode,
            ItemName = itemName,
            UomCode = "DIA",
            UomName = "Đĩa",
            Quantity = 1m,
            UnitPrice = subtotal,
            LineSubtotal = subtotal,
            TotalDiscount = discount,
            VatPercent = 8m,
            VatItemAmount = vatItem,
            ServiceChargeAmount = serviceCharge,
            ServiceChargeVatPercent = 8m,
            VatScAmount = vatSc,
            VatAmount = vatItem + vatSc,
            TotalAmount = total,
            DisplayOrder = order
        };
}
