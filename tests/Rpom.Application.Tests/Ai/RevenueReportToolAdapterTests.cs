using System.Text.Json;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Access;
using Rpom.Application.Reports;
using Rpom.Application.Reports.DetailedRevenueReport;
using Rpom.Application.Reports.RevenueReport;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Ai.Chat;
using Rpom.Infrastructure.Ai.Chat.ReportTools;

namespace Rpom.Application.Tests.Ai;

public sealed class RevenueReportToolAdapterTests
{
    [Fact]
    public async Task Summary_PreservesEveryScalarAndPassesTheBareReportFilterToISender()
    {
        ISender sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<RevenueReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(Revenue(totalRevenue: 335_502m, totalServiceCharge: 16_350m, totalPayment: 20_000m)));
        var filter = new ReportFilter(
            new DateTime(2026, 9, 1), new DateTime(2026, 9, 3), 11, 22, 33, null);
        var cache = new Dictionary<string, JsonElement>();
        var adapter = new RevenueReportToolAdapter(sender);

        AssistantToolExecution execution = await adapter.GetSummaryAsync(
            filter, null, new { fromDate = "2026-09-01", toDate = "2026-09-03", counterId = 11 },
            cache, 0, CancellationToken.None);

        execution.Status.Should().Be(AiToolCallStatus.Success);
        JsonElement data = JsonDocument.Parse(execution.OutputJson).RootElement.GetProperty("data");
        JsonElement summary = data.GetProperty("summary");
        summary.GetProperty("totalRevenue").GetDecimal().Should().Be(335_502m);
        summary.GetProperty("totalServiceCharge").GetDecimal().Should().Be(16_350m);
        summary.GetProperty("totalPayment").GetDecimal().Should().Be(20_000m);
        summary.GetProperty("vsThirtyDayAvgPct").GetDecimal().Should().Be(41m);
        summary.TryGetProperty("breakdown", out _).Should().BeFalse();
        summary.TryGetProperty("revenueTrend", out _).Should().BeFalse();
        cache.Should().ContainKey("r1");

        await sender.Received(1).Send(
            Arg.Is<RevenueReport.Query>(query =>
                query.Filter.FromDate == filter.FromDate
                && query.Filter.ToDate == filter.ToDate
                && query.Filter.CounterId == 11
                && query.Filter.AreaId == 22
                && query.Filter.ShiftId == 33),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Summary_WithExplicitComparison_ReturnsBothSummariesAndElevenDeterministicDeltas()
    {
        ISender sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<RevenueReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(
                Result.Success(Revenue(totalRevenue: 200m, totalServiceCharge: 20m, totalPayment: 10m)),
                Result.Success(Revenue(totalRevenue: 100m, totalServiceCharge: 10m, totalPayment: 0m)));
        var adapter = new RevenueReportToolAdapter(sender);
        var current = new ReportFilter(new DateTime(2026, 9, 1), new DateTime(2026, 9, 3), null, null, null, null);
        var comparison = new ReportFilter(new DateTime(2026, 8, 29), new DateTime(2026, 8, 31), null, null, null, null);

        AssistantToolExecution execution = await adapter.GetSummaryAsync(
            current, comparison, new { }, new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement explicitComparison = JsonDocument.Parse(execution.OutputJson).RootElement
            .GetProperty("data").GetProperty("summary").GetProperty("explicitComparison");
        explicitComparison.GetProperty("summary").GetProperty("totalRevenue").GetDecimal().Should().Be(100m);
        JsonElement deltas = explicitComparison.GetProperty("deltas");
        deltas.EnumerateObject().Should().HaveCount(11);
        deltas.GetProperty("totalRevenue").GetProperty("absolute").GetDecimal().Should().Be(100m);
        deltas.GetProperty("totalRevenue").GetProperty("percentage").GetDecimal().Should().Be(100m);
        deltas.GetProperty("totalPayment").GetProperty("percentage").ValueKind.Should().Be(JsonValueKind.Null);
        await sender.Received(2).Send(Arg.Any<RevenueReport.Query>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Bills_UsesTheExistingPagedHandlerResponseWithoutPostFiltering()
    {
        ISender sender = Substitute.For<ISender>();
        var bill = new DetailedRevenueReport.BillRow(
            21, 68, "T-68", new DateTime(2026, 9, 3, 12, 0, 0), "B01", "Khu A", "Quầy chính",
            "Ca sáng", "An", "Bình", 2, 3, 100m, 5m, 10m, 8m, 113m, 113m, 0m,
            "CLOSED", null, 30d, "CASH");
        var response = new DetailedRevenueReport.Response(
            [bill], new DetailedRevenueReport.SummaryRow(41, 4_100m, 100m, 4_100m, 100m), 3, 10, 41);
        sender.Send(Arg.Any<DetailedRevenueReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(response));
        var cache = new Dictionary<string, JsonElement>();
        var filter = new ReportFilter(new DateTime(2026, 9, 1), new DateTime(2026, 9, 3), 1, 2, 3, null);

        AssistantToolExecution execution = await new RevenueReportToolAdapter(sender).GetBillsAsync(
            filter, new { }, 3, 10, cache, 0, CancellationToken.None);

        JsonElement data = JsonDocument.Parse(execution.OutputJson).RootElement.GetProperty("data");
        data.GetProperty("pageNumber").GetInt32().Should().Be(3);
        data.GetProperty("pageSize").GetInt32().Should().Be(10);
        data.GetProperty("totalCount").GetInt32().Should().Be(41);
        data.GetProperty("summary").GetProperty("totalRevenue").GetDecimal().Should().Be(4_100m);
        data.GetProperty("rows").GetArrayLength().Should().Be(1);
        data.GetProperty("rows")[0].GetProperty("ticketId").GetInt64().Should().Be(68);
        cache["r1"].GetProperty("rows").GetArrayLength().Should().Be(1);
        await sender.Received(1).Send(
            Arg.Is<DetailedRevenueReport.Query>(query =>
                query.Filter == filter && query.PageNumber == 3 && query.PageSize == 10),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Dispatcher_AuthorizesBeforeParsingOrSending()
    {
        ISender sender = Substitute.For<ISender>();
        var dispatcher = new AssistantReportToolDispatcher(sender, Substitute.For<IDbContext>());

        AssistantToolExecution execution = await dispatcher.DispatchAsync(
            "getRevenueSummary", "{not-json}", new HashSet<string>(),
            new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        execution.Status.Should().Be(AiToolCallStatus.RejectedPermission);
        execution.OutputJson.Should().Contain(Permissions.ReportRevenue);
        await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
    }

    [Fact]
    public async Task Dispatcher_RejectsASingleComparisonBoundaryWithoutSending()
    {
        ISender sender = Substitute.For<ISender>();
        var dispatcher = new AssistantReportToolDispatcher(sender, Substitute.For<IDbContext>());

        AssistantToolExecution execution = await dispatcher.DispatchAsync(
            "getRevenueSummary",
            """{"fromDate":"2026-09-01","toDate":"2026-09-03","compareFromDate":"2026-08-29"}""",
            new HashSet<string> { Permissions.ReportRevenue }, new Dictionary<string, JsonElement>(), 0,
            CancellationToken.None);

        execution.Status.Should().Be(AiToolCallStatus.Error);
        execution.OutputJson.Should().Contain("validation.incomplete_comparison_range");
        await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
    }

    private static RevenueReport.Response Revenue(
        decimal totalRevenue,
        decimal totalServiceCharge,
        decimal totalPayment) => new(
        TotalRevenue: totalRevenue,
        TotalSubtotal: 2,
        TotalDiscount: 3,
        TotalServiceCharge: totalServiceCharge,
        TotalVat: 5,
        TotalRoundingAdjustment: 6,
        AverageBill: 7,
        RevenuePerGuest: 8,
        RevenuePerHour: 9,
        BillCount: 10,
        TotalGuests: 11,
        TotalItemsSold: 12,
        AverageItemsPerBill: 13,
        AverageGuestsPerBill: 14,
        DiscountedBillCount: 15,
        DiscountRate: 16,
        AverageDiscountPerDiscountedBill: 17,
        TotalDiscountPercent: 18,
        CashAmount: 19,
        QrAmount: 20,
        CashRate: 21,
        QrRate: 22,
        TotalPaidAmount: 23,
        AveragePaymentCountPerBill: 24,
        PaidVsRevenueDelta: 25,
        AverageServiceDurationMinutes: 26,
        CancelledItemCount: 27,
        CancellationRate: 28,
        RefundAmount: 29,
        OpenTicketCount: 30,
        CancelledTicketCount: 31,
        PrevPeriodRevenue: 32,
        PrevPeriodChangePct: 33,
        SameDowLastWeekRevenue: 34,
        SameDowChangePct: 35,
        ThirtyDayAvgRevenue: 40,
        VsThirtyDayAvgPct: 41,
        TotalReceive: 42,
        TotalPayment: totalPayment,
        Breakdown: [new RevenueReport.BreakdownRow("x", 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12)],
        RevenueTrend: [new RevenueReport.TrendPoint("x", 1, 2)]);
}
