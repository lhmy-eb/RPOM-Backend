using System.Text.Json;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Rpom.Application.CashDocuments.ListCashDocuments;
using Rpom.Application.Inventory.GetStockDashboard;
using Rpom.Application.Reports;
using Rpom.Application.Reports.ShiftReport;
using Rpom.Application.Reports.StockAlertReport;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;
using Rpom.Infrastructure.Ai.Chat;
using Rpom.Infrastructure.Ai.Chat.ReportTools;

namespace Rpom.Application.Tests.Ai;

public sealed class FinanceInventoryReportToolAdapterTests
{
    [Fact]
    public async Task ShiftSessions_PreservesAllNineteenFieldsAndPassesCounterAndShift()
    {
        ISender sender = Substitute.For<ISender>();
        var row = new ShiftReport.Response(
            99, 1, "Quầy chính", 2, "Ca sáng", "An", "Bình",
            new DateTime(2026, 9, 3, 1, 0, 0), new DateTime(2026, 9, 3, 8, 0, 0),
            100, 200, 201, 1, 5, 1_000, 700, 300, 50, 20);
        sender.Send(Arg.Any<ShiftReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyList<ShiftReport.Response>>([row]));
        var filter = new ReportFilter(new DateTime(2026, 9, 3), new DateTime(2026, 9, 3), 1, null, 2, null);

        AssistantToolExecution execution = await new FinanceReportToolAdapter(sender).GetShiftSessionsAsync(
            filter, 99, "An", new { }, 1, 10,
            new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement data = Data(execution);
        data.GetProperty("timeBasis").GetString().Should().Be("CashDrawerSession.ClosedAt");
        data.GetProperty("rows")[0].EnumerateObject().Should().HaveCount(19);
        data.GetProperty("rows")[0].GetProperty("totalPayment").GetDecimal().Should().Be(20);
        await sender.Received(1).Send(
            Arg.Is<ShiftReport.Query>(query => query.Filter.CounterId == 1 && query.Filter.ShiftId == 2),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CashDocuments_FiltersTheCompleteResponseAndBuildsSeparateCashMovementTotals()
    {
        ISender sender = Substitute.For<ISender>();
        IReadOnlyList<ListCashDocuments.Response> rows =
        [
            new(1, "PT-1", DocumentDirection.Receive, 7, "Thu khác", 100_000, "Khách A", null, 99, 1, "ACTIVE", new DateTime(2026, 9, 3)),
            new(2, "PC-1", DocumentDirection.Payment, 8, "Chi khác", 30_000, "Nhà cung cấp", null, 99, 1, "ACTIVE", new DateTime(2026, 9, 3)),
            new(3, "PT-OLD", DocumentDirection.Receive, 7, "Thu khác", 1, "Bỏ qua", null, 99, 1, "ACTIVE", new DateTime(2026, 9, 3)),
        ];
        sender.Send(Arg.Any<ListCashDocuments.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(rows));

        AssistantToolExecution execution = await new FinanceReportToolAdapter(sender).GetCashDocumentsAsync(
            new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 3), 1, 99, null, "ACTIVE",
            null, null, null, null, 10m, null, new { }, 1, 25,
            new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement data = Data(execution);
        JsonElement summary = data.GetProperty("summary");
        summary.GetProperty("totalDocuments").GetInt32().Should().Be(2);
        summary.GetProperty("totalReceive").GetDecimal().Should().Be(100_000);
        summary.GetProperty("totalPayment").GetDecimal().Should().Be(30_000);
        summary.GetProperty("netCashMovement").GetDecimal().Should().Be(70_000);
        data.GetProperty("rows")[0].EnumerateObject().Should().HaveCount(12);
        await sender.Received(1).Send(
            Arg.Is<ListCashDocuments.Query>(query =>
                query.CashDrawerSessionId == 99 && query.CounterId == 1
                && query.Direction == null && query.FromDate == new DateOnly(2026, 9, 1)
                && query.ToDate == new DateOnly(2026, 9, 3) && query.Status == "ACTIVE"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StockAlerts_PreservesAllNineFieldsAndMarksTheResultAsCurrentSnapshot()
    {
        ISender sender = Substitute.For<ISender>();
        IReadOnlyList<StockAlertReport.Response> rows =
        [new(9, "NL9", "Thịt", "KG", "Kilogram", 2, 5, "LOW", new DateTime(2026, 9, 3))];
        sender.Send(Arg.Any<StockAlertReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(rows));

        AssistantToolExecution execution = await new InventoryReportToolAdapter(sender).GetStockAlertsAsync(
            9, "NL9", "LOW", new { }, 1, 25,
            new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement data = Data(execution);
        data.GetProperty("rows")[0].EnumerateObject().Should().HaveCount(9);
        data.GetProperty("rows")[0].GetProperty("lastMovementAt").ValueKind.Should().Be(JsonValueKind.String);
        data.GetProperty("asOf").ValueKind.Should().Be(JsonValueKind.String);
        await sender.Received(1).Send(
            Arg.Is<StockAlertReport.Query>(query => query.Search == "NL9" && query.LowStock == true),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StockLevel_PreservesAllTenFieldsAndUsesTheDashboardHandler()
    {
        ISender sender = Substitute.For<ISender>();
        IReadOnlyList<GetStockDashboard.StockItem> rows =
        [new(9, "NL9", "Thịt", "KG", "Kilogram", 20, 3, 5, new DateTime(2026, 9, 2), new DateTime(2026, 9, 3))];
        sender.Send(Arg.Any<GetStockDashboard.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(rows));

        AssistantToolExecution execution = await new InventoryReportToolAdapter(sender).GetStockLevelAsync(
            9, "NL9", false, new { }, 1, 25,
            new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement data = Data(execution);
        data.GetProperty("rows")[0].EnumerateObject().Should().HaveCount(10);
        data.GetProperty("rows")[0].GetProperty("reservedQty").GetDecimal().Should().Be(3);
        data.GetProperty("asOf").ValueKind.Should().Be(JsonValueKind.String);
        await sender.Received(1).Send(
            Arg.Is<GetStockDashboard.Query>(query => query.Search == "NL9" && query.LowStock == false),
            Arg.Any<CancellationToken>());
    }

    private static JsonElement Data(AssistantToolExecution execution) =>
        JsonDocument.Parse(execution.OutputJson).RootElement.GetProperty("data");
}
