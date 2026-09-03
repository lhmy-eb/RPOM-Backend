using System.Text.Json;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Access;
using Rpom.Application.Ai.SalesOperations.GetCartOperations;
using Rpom.Application.Ai.SalesOperations.GetOrderItemOperations;
using Rpom.Application.Ai.SalesOperations.GetPaymentOperations;
using Rpom.Application.Ai.SalesOperations.GetTicketOperations;
using Rpom.Application.Reports.ItemReport;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Ai.Chat;

namespace Rpom.Application.Tests.Ai;

public sealed class AssistantToolDispatcherTests
{
    public static IEnumerable<object?[]> ToolPermissions()
    {
        yield return ["getRevenueSummary", Permissions.ReportRevenue];
        yield return ["getRevenueBreakdown", Permissions.ReportRevenue];
        yield return ["getRevenueBills", Permissions.ReportRevenue];
        yield return ["getCashDocuments", Permissions.CashDocumentView];
        yield return ["getShiftSessions", Permissions.ReportShift];
        yield return ["getItemSalesDetails", Permissions.ReportItemConsumption];
        yield return ["getCategoryPerformance", Permissions.ReportItemConsumption];
        yield return ["getItemPerformance", Permissions.ReportItemConsumption];
        yield return ["getTopSellers", Permissions.ReportItemConsumption];
        yield return ["getTopOrderStaffByItem", Permissions.ReportItemConsumption];
        yield return ["getIngredientConsumption", Permissions.ReportItemConsumption];
        yield return ["getStockAlerts", Permissions.ReportItemConsumption];
        yield return ["getStockLevel", Permissions.InventoryView];
        yield return ["getTicketOperations", Permissions.ReportRevenue];
        yield return ["getPaymentOperations", Permissions.ReportRevenue];
        yield return ["getCartOperations", Permissions.ReportItemConsumption];
        yield return ["getOrderItemOperations", Permissions.ReportItemConsumption];
        yield return ["explainConcept", null];
        yield return ["presentReport", null];
    }

    [Theory]
    [MemberData(nameof(ToolPermissions))]
    public async Task DispatchAsync_AuthorizesEveryDataToolBeforeParsingOrSending(
        string toolName,
        string? requiredPermission)
    {
        ISender sender = Substitute.For<ISender>();
        var dispatcher = CreateDispatcher(sender);
        string arguments = toolName switch
        {
            "presentReport" => """{"visualizations":[{"kind":"chart","title":"Test","chartType":"bar","xField":"name","series":[{"name":"Số lượng","field":"count"}],"inlineData":[{"name":"A","count":1}]}]}""",
            "explainConcept" => "{}",
            _ => "{not valid json}",
        };

        AssistantToolExecution result = await dispatcher.DispatchAsync(
            toolName, arguments, new HashSet<string>(),
            new Dictionary<string, JsonElement>(), [], 0, CancellationToken.None);

        if (requiredPermission is null)
        {
            result.Status.Should().Be(AiToolCallStatus.Success);
        }
        else
        {
            result.Status.Should().Be(AiToolCallStatus.RejectedPermission);
            result.OutputJson.Should().Contain(requiredPermission);
        }

        await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
    }

    [Fact]
    public void BoundErrorMessage_LeavesShortValuesAndTruncatesLongValues()
    {
        AssistantToolDispatcher.BoundErrorMessage(null).Should().BeNull();
        AssistantToolDispatcher.BoundErrorMessage(string.Empty).Should().BeEmpty();
        AssistantToolDispatcher.BoundErrorMessage(new string('a', 500)).Should().HaveLength(500);
        AssistantToolDispatcher.BoundErrorMessage(new string('a', 501)).Should().HaveLength(500);
    }

    [Theory]
    [InlineData("notARealTool")]
    [InlineData("getSalesByPeriod")]
    [InlineData("compareSalesPeriods")]
    [InlineData("analyzeItemPerformance")]
    [InlineData("getCashVariance")]
    public async Task DispatchAsync_ReturnsUnknownToolForUnknownAndRemovedNames(string toolName)
    {
        ISender sender = Substitute.For<ISender>();

        AssistantToolExecution result = await CreateDispatcher(sender).DispatchAsync(
            toolName, "{}", new HashSet<string>(), new Dictionary<string, JsonElement>(), [], 0,
            CancellationToken.None);

        result.Status.Should().Be(AiToolCallStatus.Error);
        result.OutputJson.Should().Contain("unknown_tool");
        await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
    }

    [Theory]
    [InlineData("{not valid json}", "validation.invalid_json")]
    [InlineData("{\"fromDate\":\"not-a-date\",\"toDate\":\"2026-09-03\"}", "validation.invalid_date")]
    [InlineData("{\"fromDate\":\"2026-09-04\",\"toDate\":\"2026-09-03\"}", "validation.invalid_range")]
    public async Task DispatchAsync_DelegatedReportReturnsStableValidationWithoutSending(
        string arguments,
        string code)
    {
        ISender sender = Substitute.For<ISender>();

        AssistantToolExecution result = await CreateDispatcher(sender).DispatchAsync(
            "getRevenueSummary", arguments, new HashSet<string> { Permissions.ReportRevenue },
            new Dictionary<string, JsonElement>(), [], 0, CancellationToken.None);

        result.Status.Should().Be(AiToolCallStatus.Error);
        result.OutputJson.Should().Contain(code);
        await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
    }

    [Theory]
    [InlineData("{\"status\":\"UNKNOWN\"}", "status must be OPEN, CLOSED, or CANCELLED")]
    [InlineData("{\"limit\":0}", "limit must be between 1 and 200")]
    [InlineData("{\"limit\":201}", "limit must be between 1 and 200")]
    public async Task DispatchAsync_KeepsOperationalValidationUnchanged(string arguments, string message)
    {
        ISender sender = Substitute.For<ISender>();

        AssistantToolExecution result = await CreateDispatcher(sender).DispatchAsync(
            "getTicketOperations", arguments, new HashSet<string> { Permissions.ReportRevenue },
            new Dictionary<string, JsonElement>(), [], 0, CancellationToken.None);

        result.Status.Should().Be(AiToolCallStatus.Error);
        result.OutputJson.Should().Contain(message);
        await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
    }

    [Fact]
    public async Task DispatchAsync_DelegatesReportAndCachesAnEmptyNormalizedPayload()
    {
        ISender sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<ItemReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyList<ItemReport.Response>>([]));
        var cache = new Dictionary<string, JsonElement>();

        AssistantToolExecution result = await CreateDispatcher(sender).DispatchAsync(
            "getItemPerformance",
            """{"fromDate":"2026-09-01","toDate":"2026-09-03","pageSize":25}""",
            new HashSet<string> { Permissions.ReportItemConsumption }, cache, [], 0,
            CancellationToken.None);

        result.Status.Should().Be(AiToolCallStatus.Success);
        JsonElement data = JsonDocument.Parse(result.OutputJson).RootElement.GetProperty("data");
        data.GetProperty("filtersApplied").GetProperty("fromDate").GetString().Should().Be("2026-09-01");
        data.GetProperty("totalCount").GetInt32().Should().Be(0);
        data.GetProperty("rows").GetArrayLength().Should().Be(0);
        data.GetProperty("isTruncated").GetBoolean().Should().BeFalse();
        cache.Should().ContainKey("r1");
        await sender.Received(1).Send(Arg.Any<ItemReport.Query>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DispatchAsync_RoutesEveryOperationalToolToItsExistingQueryAndLegacyEnvelope()
    {
        ISender sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<GetTicketOperations.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(TicketResponse()));
        sender.Send(Arg.Any<GetCartOperations.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(CartResponse()));
        sender.Send(Arg.Any<GetOrderItemOperations.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(OrderItemResponse()));
        sender.Send(Arg.Any<GetPaymentOperations.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(PaymentResponse()));

        foreach (string tool in new[]
                 {
                     "getTicketOperations", "getCartOperations",
                     "getOrderItemOperations", "getPaymentOperations",
                 })
        {
            string permission = tool is "getTicketOperations" or "getPaymentOperations"
                ? Permissions.ReportRevenue
                : Permissions.ReportItemConsumption;
            AssistantToolExecution result = await CreateDispatcher(sender).DispatchAsync(
                tool, "{}", new HashSet<string> { permission },
                new Dictionary<string, JsonElement>(), [], 0, CancellationToken.None);
            result.Status.Should().Be(AiToolCallStatus.Success);
            JsonDocument.Parse(result.OutputJson).RootElement.GetProperty("data")
                .EnumerateObject().Select(property => property.Name)
                .Should().Equal("summary", "breakdowns", "rows", "returnedCount", "totalCount", "isTruncated");
        }

        await sender.Received(1).Send(Arg.Any<GetTicketOperations.Query>(), Arg.Any<CancellationToken>());
        await sender.Received(1).Send(Arg.Any<GetCartOperations.Query>(), Arg.Any<CancellationToken>());
        await sender.Received(1).Send(Arg.Any<GetOrderItemOperations.Query>(), Arg.Any<CancellationToken>());
        await sender.Received(1).Send(Arg.Any<GetPaymentOperations.Query>(), Arg.Any<CancellationToken>());
    }

    private static GetTicketOperations.Response TicketResponse() => new(
        new GetTicketOperations.Summary("Ticket event time", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        new GetTicketOperations.Breakdowns([], []), [], 0, 0, false);

    private static GetCartOperations.Response CartResponse() => new(
        new GetCartOperations.Summary("CartItem.UpdatedAt", 0, 0, 0, 0, 0, 0, 0, 0, 0),
        new GetCartOperations.Breakdowns([], []), [], 0, 0, false);

    private static GetOrderItemOperations.Response OrderItemResponse() => new(
        new GetOrderItemOperations.Summary("OrderItem.SentAt", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        new GetOrderItemOperations.Breakdowns([], [], [], []), [], 0, 0, false);

    private static GetPaymentOperations.Response PaymentResponse() => new(
        new GetPaymentOperations.Summary("TicketPaymentDetail.ProcessedAt or CreatedAt", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        new GetPaymentOperations.Breakdowns([], [], []), [], 0, 0, false);

    private static AssistantToolDispatcher CreateDispatcher(ISender sender) => new(
        sender,
        Substitute.For<IEmbeddingService>(),
        Substitute.For<IDbContext>());
}
