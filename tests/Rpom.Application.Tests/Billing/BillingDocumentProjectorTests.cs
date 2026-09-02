using FluentAssertions;
using Rpom.Application.Billing.DocumentProjection;

namespace Rpom.Application.Tests.Billing;

public sealed class BillingDocumentProjectorTests
{
    public static TheoryData<decimal, decimal, decimal> ServiceChargeRoundingCases => new()
    {
        { 10.3m, 110m, 10m },
        { 10.5m, 111m, 11m }
    };

    [Fact]
    public void SeparatesServiceChargeAndPreservesAcceptedInvoiceTotals()
    {
        BillingDocumentSource source = Source(
            totalAmount: 335_502m,
            vatAmount: 24_852m,
            serviceChargeAmount: 16_350m,
            serviceChargeVatPercent: 8m,
            Line("GA", "Gỏi gà xé phay", 89_000m, 8_900m, 8m, 6_408m, 4_450m, 356m, 1),
            Line("TOM", "Gỏi tôm càng", 139_000m, 13_900m, 8m, 10_008m, 6_950m, 556m, 2),
            Line("NOM", "Nộm sứa hoa chuối", 99_000m, 9_900m, 8m, 7_128m, 4_950m, 396m, 3));

        var result = BillingDocumentProjector.Project(source);

        result.IsSuccess.Should().BeTrue();
        BillingDocument projection = result.Value;
        projection.Lines.Should().HaveCount(4);
        projection.Lines.Count(x => x.IsServiceCharge).Should().Be(1);
        projection.Lines.Where(x => !x.IsServiceCharge).Sum(x => x.TotalGoods).Should().Be(327_000m);
        projection.Lines.Single(x => x.IsServiceCharge).AmountWithoutVat.Should().Be(16_350m);
        projection.Lines.Where(x => !x.IsServiceCharge).Sum(x => x.VatAmount).Should().Be(23_544m);
        projection.Lines.Single(x => x.IsServiceCharge).VatAmount.Should().Be(1_308m);
        projection.Lines.Sum(x => x.TotalAmount).Should().Be(335_502m);
    }

    [Fact]
    public void IncludesChoicePriceInDocumentUnitPrice()
    {
        BillingDocumentSourceLine line = Line(
            "MON", "Món có topping", 200m, 0m, 0m, 0m, 0m, 0m, 1,
            quantity: 2m, unitPrice: 90m, choicePricePerUnit: 10m);
        BillingDocumentSource source = Source(200m, 0m, 0m, 0m, line);

        BillingDocumentLine projected = BillingDocumentProjector.Project(source)
            .Value.Lines.Should().ContainSingle().Subject;

        projected.UnitPrice.Should().Be(100m);
        projected.TotalGoods.Should().Be(200m);
        (projected.Quantity * projected.UnitPrice).Should().Be(projected.TotalGoods);
    }

    [Theory]
    [MemberData(nameof(ServiceChargeRoundingCases))]
    public void ProjectsServiceChargeToWholeVndAwayFromZero(
        decimal serviceCharge, decimal ticketTotal, decimal expected)
    {
        BillingDocumentSource source = Source(
            ticketTotal, 0m, serviceCharge, 0m,
            Line(
                "MON", "Món", 100m, 0m, 0m, 0m, serviceCharge, 0m, 1,
                serviceChargeVatPercent: 0m));

        BillingDocumentLine projected = BillingDocumentProjector.Project(source)
            .Value.Lines.Single(x => x.IsServiceCharge);

        projected.AmountWithoutVat.Should().Be(expected);
        projected.AmountWithoutVat.Should().Be(decimal.Truncate(projected.AmountWithoutVat));
    }

    [Fact]
    public void WithoutServiceChargeBalancesOneDongResidualThroughDisplayedDiscount()
    {
        BillingDocumentSource source = Source(
            108m, 8m, 0m, 0m,
            Line("MON", "Món", 100m, .5m, 8m, 8m, 0m, 0m, 1));

        BillingDocumentLine projected = BillingDocumentProjector.Project(source)
            .Value.Lines.Should().ContainSingle().Subject;

        projected.DiscountAmount.Should().Be(0m);
        projected.AmountWithoutVat.Should().Be(100m);
        projected.TotalAmount.Should().Be(108m);
    }

    [Fact]
    public void DiscountBalancingSkipsCandidateWhoseVatWouldChange()
    {
        BillingDocumentSource source = Source(
            110_104m,
            10_000m,
            0m,
            0m,
            Line("VAT10", "Món VAT 10%", 100_005m, .5m, 10m, 10_000m, 0m, 0m, 1),
            Line("VAT0", "Món VAT 0%", 100m, 1m, 0m, 0m, 0m, 0m, 2));

        BillingDocument projection = BillingDocumentProjector.Project(source).Value;

        projection.Lines[0].DiscountAmount.Should().Be(1m);
        projection.Lines[0].VatAmount.Should().Be(10_000m);
        projection.Lines[1].DiscountAmount.Should().Be(0m);
        projection.Lines.Sum(x => x.TotalAmount).Should().Be(110_104m);
    }

    [Fact]
    public void RejectsNegativeVatRateEvenWhenArithmeticBalances()
    {
        BillingDocumentSourceLine line = Line(
            "MON", "Món", 100m, 0m, -10m, -10m, 0m, 0m, 1,
            serviceChargeVatPercent: 0m);

        AssertDataIntegrityFailure(Source(90m, -10m, 0m, 0m, line));
    }

    [Fact]
    public void SupportsNegativeQuantityRefundLineFromTheSalesDomain()
    {
        BillingDocumentSource source = Source(
            54m,
            4m,
            0m,
            0m,
            Line("SALE", "Món bán", 100m, 0m, 8m, 8m, 0m, 0m, 1),
            Line(
                "REFUND", "Món hoàn", -50m, 0m, 8m, -4m, 0m, 0m, 2,
                quantity: -1m, unitPrice: 50m, serviceChargeVatPercent: 0m));

        BillingDocument projection = BillingDocumentProjector.Project(source).Value;

        BillingDocumentLine refund = projection.Lines.Single(x => x.ItemCode == "REFUND");
        refund.Quantity.Should().Be(-1m);
        refund.AmountWithoutVat.Should().Be(-50m);
        refund.VatAmount.Should().Be(-4m);
        refund.TotalAmount.Should().Be(-54m);
        projection.Lines.Sum(x => x.TotalAmount).Should().Be(54m);
    }

    [Fact]
    public void SupportsDiscountedNegativeQuantityRefundLine()
    {
        BillingDocumentSource source = Source(
            119m,
            9m,
            0m,
            0m,
            Line("SALE", "Món bán", 200m, 0m, 8m, 16m, 0m, 0m, 1),
            Line(
                "REFUND", "Món hoàn có chiết khấu", -100m, -10m, 8m, -7m, 0m, 0m, 2,
                quantity: -1m, unitPrice: 100m, serviceChargeVatPercent: 0m));

        BillingDocument projection = BillingDocumentProjector.Project(source).Value;

        BillingDocumentLine refund = projection.Lines.Single(x => x.ItemCode == "REFUND");
        refund.TotalGoods.Should().Be(-100m);
        refund.DiscountAmount.Should().Be(-10m);
        refund.AmountWithoutVat.Should().Be(-90m);
        refund.VatAmount.Should().Be(-7m);
        refund.TotalAmount.Should().Be(-97m);
    }

    [Fact]
    public void RejectsPositiveQuantityWithNegativeUnitPrice()
    {
        BillingDocumentSourceLine line = Line(
            "BAD", "Giá âm không phải refund", -100m, 0m, 8m, -8m, 0m, 0m, 1,
            quantity: 1m, unitPrice: -100m, serviceChargeVatPercent: 0m);

        AssertDataIntegrityFailure(Source(-108m, -8m, 0m, 0m, line));
    }

    [Fact]
    public void RejectsMismatchedVatComponents()
    {
        BillingDocumentSourceLine line = Line(
            "MON", "Món", 100m, 0m, 8m, 8m, 0m, 0m, 1) with { VatAmount = 9m };

        AssertDataIntegrityFailure(Source(108m, 8m, 0m, 0m, line));
    }

    [Fact]
    public void RejectsServiceChargeRateDifferentFromHeaderSnapshot()
    {
        BillingDocumentSourceLine line = Line(
            "MON", "Món", 100m, 0m, 8m, 8m, 10m, 1m, 1) with
        {
            ServiceChargeVatPercent = 10m
        };

        AssertDataIntegrityFailure(Source(119m, 9m, 10m, 8m, line));
    }

    [Fact]
    public void RejectsUnitPriceThatCannotRepresentRoundedLineSubtotal()
    {
        BillingDocumentSourceLine line = Line(
            "MON", "Món", 21m, 0m, 0m, 0m, 0m, 0m, 1,
            quantity: 2m, unitPrice: 10.5m);

        AssertDataIntegrityFailure(Source(21m, 0m, 0m, 0m, line));
    }

    [Fact]
    public void RejectsHeaderThatCannotBeBalancedWithoutNegativeDiscount()
    {
        BillingDocumentSource source = Source(
            101m, 0m, 0m, 0m,
            Line("MON", "Món", 100m, 0m, 0m, 0m, 0m, 0m, 1));

        AssertDataIntegrityFailure(source);
    }

    private static void AssertDataIntegrityFailure(BillingDocumentSource source)
    {
        var result = BillingDocumentProjector.Project(source);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("BillingDocument.DataIntegrity");
    }

    private static BillingDocumentSource Source(
        decimal totalAmount,
        decimal vatAmount,
        decimal serviceChargeAmount,
        decimal serviceChargeVatPercent,
        params BillingDocumentSourceLine[] lines) =>
        new(totalAmount, vatAmount, serviceChargeAmount, serviceChargeVatPercent, lines);

    private static BillingDocumentSourceLine Line(
        string itemCode,
        string itemName,
        decimal lineSubtotal,
        decimal discountAmount,
        decimal vatPercent,
        decimal vatItemAmount,
        decimal serviceChargeAmount,
        decimal vatScAmount,
        int displayOrder,
        decimal quantity = 1m,
        decimal? unitPrice = null,
        decimal choicePricePerUnit = 0m,
        decimal serviceChargeVatPercent = 8m) =>
        new(
            itemCode,
            itemName,
            "DIA",
            "Đĩa",
            quantity,
            unitPrice ?? lineSubtotal / quantity - choicePricePerUnit,
            choicePricePerUnit,
            lineSubtotal,
            discountAmount,
            0m,
            0m,
            vatPercent,
            vatItemAmount,
            serviceChargeAmount,
            serviceChargeVatPercent,
            vatScAmount,
            vatItemAmount + vatScAmount,
            displayOrder);
}
