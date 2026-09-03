using System.Text.Json;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Rpom.Application.Reports;
using Rpom.Application.Reports.CategoryReport;
using Rpom.Application.Reports.IngredientConsumption;
using Rpom.Application.Reports.ItemReport;
using Rpom.Application.Reports.ItemSalesDetail;
using Rpom.Application.Reports.TopOrderStaffByItemReport;
using Rpom.Application.Reports.TopSellerReport;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Ai.Chat;
using Rpom.Infrastructure.Ai.Chat.ReportTools;

namespace Rpom.Application.Tests.Ai;

public sealed class SalesReportToolAdapterTests
{
    private static readonly ReportFilter Filter = new(
        new DateTime(2026, 9, 1), new DateTime(2026, 9, 3), 1, 2, null, 5);

    [Fact]
    public async Task ItemSalesDetails_PreservesNestedResponseAndPassesTicketBeforeHandlerPaging()
    {
        ISender sender = Substitute.For<ISender>();
        var item = new ItemSalesDetail.BillItemRow(
            1, "I1", "Phở", "TÔ", 2, 50, 5, 8, 110, 10, 108, "Thêm bò");
        var bill = new ItemSalesDetail.BillWithItems(
            1, 68, "T-68", new DateTime(2026, 9, 3), "B01", "Khu A", "An", 2,
            100, 10, 5, 103, 103, "CLOSED", [item]);
        var response = new ItemSalesDetail.Response(
            [bill], new ItemSalesDetail.SummaryRow(1, 1, 2, 103, 10, 103), 2, 2, 3);
        sender.Send(Arg.Any<ItemSalesDetail.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(response));

        AssistantToolExecution execution = await new SalesReportToolAdapter(sender).GetItemSalesDetailsAsync(
            Filter, 68, new { }, 2, 2, new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement data = Data(execution);
        data.GetProperty("summary").EnumerateObject().Should().HaveCount(6);
        data.GetProperty("rows")[0].EnumerateObject().Should().HaveCount(15);
        data.GetProperty("rows")[0].GetProperty("items")[0].EnumerateObject().Should().HaveCount(12);
        data.GetProperty("pageNumber").GetInt32().Should().Be(2);
        data.GetProperty("totalCount").GetInt32().Should().Be(3);
        await sender.Received(1).Send(
            Arg.Is<ItemSalesDetail.Query>(query =>
                query.TicketId == 68 && query.PageNumber == 2 && query.PageSize == 2),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CategoryPerformance_PreservesFieldsAndSafelyFiltersTheCompleteResponse()
    {
        ISender sender = Substitute.For<ISender>();
        IReadOnlyList<CategoryReport.Response> response =
        [
            new(4, "Khác", null, 1, 2, 3),
            new(5, "Món chính", "Hàng bán", 10, 20_000, 1_000),
        ];
        sender.Send(Arg.Any<CategoryReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(response));

        AssistantToolExecution execution = await new SalesReportToolAdapter(sender).GetCategoryPerformanceAsync(
            Filter, 5, new { }, 1, 25, new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement row = Data(execution).GetProperty("rows")[0];
        row.GetProperty("categoryId").GetInt32().Should().Be(5);
        row.GetProperty("totalDiscount").GetDecimal().Should().Be(1_000);
        row.EnumerateObject().Should().HaveCount(6);
    }

    [Fact]
    public async Task ItemPerformance_PassesCategoryToHandlerThenNarrowsTheCompleteResponseByItem()
    {
        ISender sender = Substitute.For<ISender>();
        IReadOnlyList<ItemReport.Response> response =
        [
            new(6, "I6", "Khác", "DĨA", 1, 2, 3, 1),
            new(7, "I7", "Gỏi", "DĨA", 2, 200_000, 10_000, 4),
        ];
        sender.Send(Arg.Any<ItemReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(response));

        AssistantToolExecution execution = await new SalesReportToolAdapter(sender).GetItemPerformanceAsync(
            Filter, 7, new { }, 1, 25, new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement row = Data(execution).GetProperty("rows")[0];
        row.GetProperty("itemId").GetInt32().Should().Be(7);
        row.GetProperty("billCount").GetInt32().Should().Be(4);
        row.EnumerateObject().Should().HaveCount(8);
        await sender.Received(1).Send(
            Arg.Is<ItemReport.Query>(query => query.Filter.CategoryId == 5),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TopSellers_PreservesRankingAndPassesLowercaseRankingMode()
    {
        ISender sender = Substitute.For<ISender>();
        IReadOnlyList<TopSellerReport.Response> response =
        [new(1, 7, "I7", "Gỏi", 10, 200_000, 42.5m)];
        sender.Send(Arg.Any<TopSellerReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(response));

        AssistantToolExecution execution = await new SalesReportToolAdapter(sender).GetTopSellersAsync(
            Filter, 15, "QUANTITY", new { }, new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement row = Data(execution).GetProperty("rows")[0];
        row.GetProperty("rank").GetInt32().Should().Be(1);
        row.GetProperty("percentageOfTotal").GetDecimal().Should().Be(42.5m);
        row.EnumerateObject().Should().HaveCount(7);
        await sender.Received(1).Send(
            Arg.Is<TopSellerReport.Query>(query => query.TopN == 15 && query.By == "quantity"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TopOrderStaff_PreservesAllItemAndNestedStaffFields()
    {
        ISender sender = Substitute.For<ISender>();
        IReadOnlyList<TopOrderStaffByItemReport.Response> response =
        [new(7, "I7", "Gỏi", "DĨA", 10, [new(1, 9, "An", 6, 60)])];
        sender.Send(Arg.Any<TopOrderStaffByItemReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(response));

        AssistantToolExecution execution = await new SalesReportToolAdapter(sender).GetTopOrderStaffAsync(
            Filter, 7, "Gỏi", new { }, 1, 5, new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement row = Data(execution).GetProperty("rows")[0];
        row.EnumerateObject().Should().HaveCount(6);
        row.GetProperty("topStaff")[0].EnumerateObject().Should().HaveCount(5);
        row.GetProperty("topStaff")[0].GetProperty("percentageOfItemQuantity").GetDecimal().Should().Be(60);
        await sender.Received(1).Send(
            Arg.Is<TopOrderStaffByItemReport.Query>(query => query.ItemId == 7 && query.Search == "Gỏi"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IngredientConsumption_PreservesFieldsAndNeverAddsCounterOrAreaToTheQuery()
    {
        ISender sender = Substitute.For<ISender>();
        IReadOnlyList<IngredientConsumption.Response> response =
        [new(9, "NL9", "Thịt", "KG", 10, 70, 12.5m)];
        sender.Send(Arg.Any<IngredientConsumption.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(response));
        var restaurantWide = Filter with { CounterId = null, AreaId = null, ShiftId = null, CategoryId = null };

        AssistantToolExecution execution = await new SalesReportToolAdapter(sender).GetIngredientConsumptionAsync(
            restaurantWide, 9, new { }, 1, 25, new Dictionary<string, JsonElement>(), 0, CancellationToken.None);

        JsonElement row = Data(execution).GetProperty("rows")[0];
        row.GetProperty("ingredientItemId").GetInt32().Should().Be(9);
        row.GetProperty("percentUsed").GetDecimal().Should().Be(12.5m);
        row.EnumerateObject().Should().HaveCount(7);
        await sender.Received(1).Send(
            Arg.Is<IngredientConsumption.Query>(query =>
                query.ItemId == 9 && query.Filter.CounterId == null && query.Filter.AreaId == null),
            Arg.Any<CancellationToken>());
    }

    private static JsonElement Data(AssistantToolExecution execution) =>
        JsonDocument.Parse(execution.OutputJson).RootElement.GetProperty("data");
}
