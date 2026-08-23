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
using Rpom.Application.Reports.RevenueReport;
using Rpom.Application.Reports.TopOrderStaffByItemReport;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Ai.Chat;

namespace Rpom.Application.Tests.Ai;

public sealed class AssistantToolDispatcherTests
{
    public static IEnumerable<object?[]> ToolPermissions()
    {
        yield return ["getSalesByPeriod", Permissions.ReportRevenue];
        yield return ["compareSalesPeriods", Permissions.ReportRevenue];
        yield return ["getTicketOperations", Permissions.ReportRevenue];
        yield return ["getPaymentOperations", Permissions.ReportRevenue];
        yield return ["getTopSellers", Permissions.ReportItemConsumption];
        yield return ["analyzeItemPerformance", Permissions.ReportItemConsumption];
        yield return ["getIngredientConsumption", Permissions.ReportItemConsumption];
        yield return ["getTopOrderStaffByItem", Permissions.ReportItemConsumption];
        yield return ["getCartOperations", Permissions.ReportItemConsumption];
        yield return ["getOrderItemOperations", Permissions.ReportItemConsumption];
        yield return ["getCashVariance", Permissions.ReportShift];
        yield return ["getStockLevel", Permissions.InventoryView];
        yield return ["explainConcept", null];
        yield return ["presentReport", null];
    }

    [Theory]
    [MemberData(nameof(ToolPermissions))]
    public async Task DispatchAsync_RejectsEveryDataToolBeforeParsingOrSending_WhenPermissionIsMissing(
        string toolName, string? requiredPermission)
    {
        ISender sender = Substitute.For<ISender>();
        var dispatcher = CreateDispatcher(sender);
        string arguments = toolName switch
        {
            "presentReport" => "{\"visualizations\":[]}",
            "explainConcept" => "{}",
            _ => "{not valid json}",
        };

        AssistantToolExecution result = await dispatcher.DispatchAsync(
            toolName,
            arguments,
            new HashSet<string>(),
            new Dictionary<string, JsonElement>(),
            [],
            0,
            CancellationToken.None);

        if (requiredPermission is null)
        {
            result.Status.Should().Be(AiToolCallStatus.Success);
            await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
            return;
        }

        result.Status.Should().Be(AiToolCallStatus.RejectedPermission);
        result.OutputJson.Should().Be(
            $$"""{"error":"permission_denied","code":"{{requiredPermission}}","message":"This tool requires {{requiredPermission}}","type":"AUTHORIZATION"}""");
        result.ErrorMessage.Should().Be($"This tool requires {requiredPermission}");
        await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
    }

    [Fact]
    public void BoundErrorMessage_LeavesEmptyAndAtMost500CharactersUntouched_AndTruncatesLongerValues()
    {
        AssistantToolDispatcher.BoundErrorMessage(null).Should().BeNull();
        AssistantToolDispatcher.BoundErrorMessage(string.Empty).Should().BeEmpty();
        AssistantToolDispatcher.BoundErrorMessage(new string('a', 500)).Should().HaveLength(500);
        AssistantToolDispatcher.BoundErrorMessage(new string('a', 501)).Should().HaveLength(500);
    }

    [Fact]
    public async Task DispatchAsync_ReturnsStructuredUnknownToolError()
    {
        ISender sender = Substitute.For<ISender>();
        var dispatcher = CreateDispatcher(sender);

        AssistantToolExecution result = await dispatcher.DispatchAsync(
            "notARealTool", "{}", new HashSet<string>(), new Dictionary<string, JsonElement>(), [], 0,
            CancellationToken.None);

        result.Status.Should().Be(AiToolCallStatus.Error);
        result.OutputJson.Should().Be(
            """{"error":"unknown_tool","code":"tool.unknown","message":"Unknown tool: notARealTool","type":"VALIDATION"}""");
        await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
    }

    [Theory]
    [InlineData("{not valid json}", "validation.invalid_json", "arguments must be valid JSON")]
    [InlineData("{\"fromDate\":\"not-a-date\"}", "validation.invalid_date", "fromDate must be an ISO date")]
    [InlineData("{\"fromDate\":\"2026-08-24\",\"toDate\":\"2026-08-23\"}", "validation.invalid_range", "fromDate must be on or before toDate")]
    public async Task DispatchAsync_ReturnsStructuredValidationFailureWithoutSending_ForInvalidRevenueArguments(
        string arguments, string code, string message)
    {
        ISender sender = Substitute.For<ISender>();
        var dispatcher = CreateDispatcher(sender);

        AssistantToolExecution result = await dispatcher.DispatchAsync(
            "getSalesByPeriod", arguments, new HashSet<string> { Permissions.ReportRevenue },
            new Dictionary<string, JsonElement>(), [], 0, CancellationToken.None);

        result.Status.Should().Be(AiToolCallStatus.Error);
        result.OutputJson.Should().Be(
            $$"""{"error":"invalid_arguments","code":"{{code}}","message":"{{message}}","type":"VALIDATION"}""");
        await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
    }

    [Theory]
    [InlineData("{\"status\":\"UNKNOWN\"}", "status must be OPEN, CLOSED, or CANCELLED")]
    [InlineData("{\"limit\":0}", "limit must be between 1 and 200")]
    [InlineData("{\"limit\":201}", "limit must be between 1 and 200")]
    public async Task DispatchAsync_ReturnsStructuredValidationFailureWithoutSending_ForInvalidOperationalArguments(
        string arguments, string message)
    {
        ISender sender = Substitute.For<ISender>();
        var dispatcher = CreateDispatcher(sender);

        AssistantToolExecution result = await dispatcher.DispatchAsync(
            "getTicketOperations", arguments, new HashSet<string> { Permissions.ReportRevenue },
            new Dictionary<string, JsonElement>(), [], 0, CancellationToken.None);

        result.Status.Should().Be(AiToolCallStatus.Error);
        string code = message.StartsWith("limit", StringComparison.Ordinal)
            ? "validation.invalid_range"
            : "validation.invalid_arguments";
        result.OutputJson.Should().Be(
            $$"""{"error":"invalid_arguments","code":"{{code}}","message":"{{message}}","type":"VALIDATION"}""");
        await sender.DidNotReceiveWithAnyArgs().Send(default!, default);
    }

    [Fact]
    public async Task DispatchAsync_ReturnsStructuredQueryFailureWithoutReadingResultValue()
    {
        ISender sender = Substitute.For<ISender>();
        var error = new Error("report.unavailable", "The report is temporarily unavailable", ErrorType.Problem);
        sender.Send(Arg.Any<RevenueReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<RevenueReport.Response>(error));
        var dispatcher = CreateDispatcher(sender);

        AssistantToolExecution result = await dispatcher.DispatchAsync(
            "getSalesByPeriod", "{\"fromDate\":\"2026-08-23\",\"toDate\":\"2026-08-23\"}",
            new HashSet<string> { Permissions.ReportRevenue }, new Dictionary<string, JsonElement>(), [], 0,
            CancellationToken.None);

        result.Status.Should().Be(AiToolCallStatus.Error);
        result.ErrorMessage.Should().Be(error.Description);
        result.OutputJson.Should().Be(
            """{"error":"query_failed","code":"report.unavailable","message":"The report is temporarily unavailable","type":"PROBLEM"}""");
    }

    [Fact]
    public async Task DispatchAsync_BoundsQueryFailureErrorMessageBeforeItCanBeLogged()
    {
        ISender sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<RevenueReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<RevenueReport.Response>(
                new Error("report.long_error", new string('x', 501), ErrorType.Failure)));
        var dispatcher = CreateDispatcher(sender);

        AssistantToolExecution result = await dispatcher.DispatchAsync(
            "getSalesByPeriod", "{}", new HashSet<string> { Permissions.ReportRevenue },
            new Dictionary<string, JsonElement>(), [], 0, CancellationToken.None);

        result.Status.Should().Be(AiToolCallStatus.Error);
        result.ErrorMessage.Should().HaveLength(500);
    }

    [Fact]
    public async Task DispatchAsync_MapsTopOrderStaffToAFlatFullSetBreakdown()
    {
        ISender sender = Substitute.For<ISender>();
        IReadOnlyList<TopOrderStaffByItemReport.Response> report =
        [
            new(1, "A", "A", "EA", 10m,
            [new(1, 7, "Seven", 6m, 60m), new(2, 8, "Eight", 2m, 20m), new(3, 9, "Nine", 1m, 10m)]),
        ];
        sender.Send(Arg.Any<TopOrderStaffByItemReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(report));
        var cache = new Dictionary<string, JsonElement>();

        AssistantToolExecution execution = await CreateDispatcher(sender).DispatchAsync(
            "getTopOrderStaffByItem", "{\"fromDate\":\"2026-08-20\",\"toDate\":\"2026-08-20\",\"itemId\":1}",
            new HashSet<string> { Permissions.ReportItemConsumption }, cache, [], 0, CancellationToken.None);

        execution.Status.Should().Be(AiToolCallStatus.Success);
        JsonElement data = JsonDocument.Parse(execution.OutputJson).RootElement.GetProperty("data");
        JsonElement breakdown = data.GetProperty("breakdowns").GetProperty("topStaffByItem");
        breakdown.GetArrayLength().Should().Be(4);
        breakdown.EnumerateArray().Select(row => row.GetProperty("staffName").GetString())
            .Should().Equal("Seven", "Eight", "Nine", "Other staff");
        cache["r1"].GetProperty("rows").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task DispatchAsync_MapsItemsBeyondTopTenToOneCompleteOtherItemsBucket()
    {
        ISender sender = Substitute.For<ISender>();
        IReadOnlyList<TopOrderStaffByItemReport.Response> report = Enumerable.Range(1, 11)
            .Select(id => new TopOrderStaffByItemReport.Response(
                id, $"I{id}", $"Item {id}", "EA", 12 - id,
                [new TopOrderStaffByItemReport.StaffRank(1, id, $"Staff {id}", 12 - id, 100m)]))
            .ToList();
        sender.Send(Arg.Any<TopOrderStaffByItemReport.Query>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(report));

        AssistantToolExecution execution = await CreateDispatcher(sender).DispatchAsync(
            "getTopOrderStaffByItem", "{}", new HashSet<string> { Permissions.ReportItemConsumption },
            new Dictionary<string, JsonElement>(), [], 0, CancellationToken.None);

        JsonElement rows = JsonDocument.Parse(execution.OutputJson).RootElement
            .GetProperty("data").GetProperty("breakdowns").GetProperty("topStaffByItem");
        rows.EnumerateArray().Count(row => row.GetProperty("itemName").GetString() == "Other items").Should().Be(1);
        rows.EnumerateArray().Single(row => row.GetProperty("itemName").GetString() == "Other items")
            .GetProperty("itemTotalQuantity").GetDecimal().Should().Be(1m);
    }

    [Fact]
    public async Task DispatchAsync_RoutesEachNewOperationalToolToItsMatchingQuery()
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
        var dispatcher = CreateDispatcher(sender);

        foreach (string tool in new[] { "getTicketOperations", "getCartOperations", "getOrderItemOperations", "getPaymentOperations" })
        {
            string permission = tool is "getTicketOperations" or "getPaymentOperations"
                ? Permissions.ReportRevenue : Permissions.ReportItemConsumption;
            AssistantToolExecution result = await dispatcher.DispatchAsync(tool, "{}", new HashSet<string> { permission },
                new Dictionary<string, JsonElement>(), [], 0, CancellationToken.None);
            result.Status.Should().Be(AiToolCallStatus.Success);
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
