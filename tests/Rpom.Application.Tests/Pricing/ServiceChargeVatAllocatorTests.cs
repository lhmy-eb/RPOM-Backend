using FluentAssertions;
using Rpom.Application.Abstraction.Pricing;

namespace Rpom.Application.Tests.Pricing;

public sealed class ServiceChargeVatAllocatorTests
{
    [Fact]
    public void TwoRoundedDownLinesAllocateOneVndUpwardByStableId()
    {
        ServiceChargeVatAllocationLine[] lines =
        [
            AllocationLine(id: 20, serviceCharge: 5m, vatSc: 0m),
            AllocationLine(id: 10, serviceCharge: 5m, vatSc: 0m)
        ];

        ServiceChargeVatAllocationResult result =
            ServiceChargeVatAllocator.Allocate(lines, 8m);

        result.TotalVatScAmount.Should().Be(1m);
        result.Lines.Sum(x => x.VatScAmount).Should().Be(1m);
        result.Lines[0].VatScAmount.Should().Be(0m);
        result.Lines[1].VatScAmount.Should().Be(1m);
        result.Lines[1].VatAmount.Should().Be(1m);
        result.Lines[1].LineTotal.Should().Be(106m);
    }

    [Fact]
    public void TwoRoundedUpLinesAllocateOneVndDownwardByStableId()
    {
        ServiceChargeVatAllocationLine[] lines =
        [
            AllocationLine(id: 20, serviceCharge: 7.5m, vatSc: 1m),
            AllocationLine(id: 10, serviceCharge: 7.5m, vatSc: 1m)
        ];

        ServiceChargeVatAllocationResult result =
            ServiceChargeVatAllocator.Allocate(lines, 8m);

        result.TotalVatScAmount.Should().Be(1m);
        result.Lines.Sum(x => x.VatScAmount).Should().Be(1m);
        result.Lines[0].VatScAmount.Should().Be(1m);
        result.Lines[1].VatScAmount.Should().Be(0m);
        result.Lines[1].VatAmount.Should().Be(0m);
        result.Lines[1].LineTotal.Should().Be(107.5m);
    }

    [Fact]
    public void RepeatedAllocationIsDeterministicAndDoesNotCarryDeltaOnRefundLine()
    {
        ServiceChargeVatAllocationLine[] lines =
        [
            AllocationLine(id: 20, serviceCharge: 5m, vatSc: 0m),
            AllocationLine(id: 10, serviceCharge: 5m, vatSc: 0m),
            AllocationLine(id: 1, serviceCharge: -1m, vatSc: 0m, lineTotal: -101m)
        ];

        ServiceChargeVatAllocationResult first =
            ServiceChargeVatAllocator.Allocate(lines, 8m);
        ServiceChargeVatAllocationResult second =
            ServiceChargeVatAllocator.Allocate(lines, 8m);

        second.Should().BeEquivalentTo(first, options => options.WithStrictOrdering());
        second.TotalVatScAmount.Should().Be(1m);
        second.Lines[2].ServiceChargeAmount.Should().Be(-1m);
        second.Lines[2].VatScAmount.Should().Be(0m);
        second.Lines[2].LineTotal.Should().Be(-101m);
    }

    [Fact]
    public void NoServiceChargeLeavesEveryPricingResultUnchanged()
    {
        ServiceChargeVatAllocationLine[] lines =
        [
            AllocationLine(id: 1, serviceCharge: 0m, vatSc: 0m, vatItem: 8m)
        ];

        ServiceChargeVatAllocationResult result =
            ServiceChargeVatAllocator.Allocate(lines, 8m);

        result.TotalVatScAmount.Should().Be(0m);
        result.Lines.Should().Equal(lines.Select(x => x.Pricing));
    }

    [Fact]
    public async Task FractionalProvisionalVatAllocatesTheRemainingFractionWithoutLooping()
    {
        ServiceChargeVatAllocationLine[] lines =
        [
            AllocationLine(id: 10, serviceCharge: 5m, vatSc: 0.4m),
            AllocationLine(id: 20, serviceCharge: 5m, vatSc: 0.4m)
        ];

        ServiceChargeVatAllocationResult result = await Task.Run(
                () => ServiceChargeVatAllocator.Allocate(lines, 8m))
            .WaitAsync(TimeSpan.FromSeconds(1));

        result.TotalVatScAmount.Should().Be(1m);
        result.Lines.Sum(x => x.VatScAmount).Should().Be(1m);
        result.Lines.Select(x => x.VatScAmount).Should().Equal(0.6m, 0.4m);
        result.Lines[0].VatAmount.Should().Be(0.6m);
        result.Lines[0].LineTotal.Should().Be(105.6m);
    }

    [Fact]
    public void FractionalDownwardDeltaIsSpreadWithoutMakingAnyVatNegative()
    {
        ServiceChargeVatAllocationLine[] lines =
        [
            AllocationLine(id: 10, serviceCharge: 3.1m, vatSc: 0.2m),
            AllocationLine(id: 20, serviceCharge: 3.1m, vatSc: 0.2m)
        ];

        ServiceChargeVatAllocationResult result =
            ServiceChargeVatAllocator.Allocate(lines, 8m);

        result.TotalVatScAmount.Should().Be(0m);
        result.Lines.Sum(x => x.VatScAmount).Should().Be(0m);
        result.Lines.Should().OnlyContain(x => x.VatScAmount >= 0m);
        result.Lines.Select(x => x.VatScAmount).Should().Equal(0m, 0m);
    }

    [Fact]
    public void OnePositiveCarrierCanReceiveSeveralWholeVndAdjustments()
    {
        var lines = new List<ServiceChargeVatAllocationLine>
        {
            AllocationLine(id: 1, serviceCharge: 500m, vatSc: 40m)
        };
        lines.AddRange(Enumerable.Range(2, 10)
            .Select(id => AllocationLine(id, serviceCharge: -5m, vatSc: 0m, lineTotal: -105m)));

        ServiceChargeVatAllocationResult result =
            ServiceChargeVatAllocator.Allocate(lines, 8m);

        result.TotalVatScAmount.Should().Be(36m);
        result.Lines.Sum(x => x.VatScAmount).Should().Be(36m);
        result.Lines[0].VatScAmount.Should().Be(36m);
        result.Lines.Skip(1).Should().OnlyContain(x => x.VatScAmount == 0m);
    }

    private static ServiceChargeVatAllocationLine AllocationLine(
        long id,
        decimal serviceCharge,
        decimal vatSc,
        decimal vatItem = 0m,
        decimal? lineTotal = null)
    {
        decimal vat = vatItem + vatSc;
        return new ServiceChargeVatAllocationLine(
            id,
            new LinePricingResult(
                LineSubtotal: 100m,
                LineDiscountAmount: 0m,
                TicketDiscountAmount: 0m,
                TotalDiscountAmount: 0m,
                ServiceChargeAmount: serviceCharge,
                VatItemAmount: vatItem,
                VatScAmount: vatSc,
                VatAmount: vat,
                LineTotal: lineTotal ?? 100m + serviceCharge + vat));
    }
}
