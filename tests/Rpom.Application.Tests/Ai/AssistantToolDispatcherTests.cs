using System.Text.Json;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Access;
using Rpom.Application.Reports.RevenueReport;
using Rpom.Domain.Common;
using Rpom.Domain.Ai;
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

    private static AssistantToolDispatcher CreateDispatcher(ISender sender) => new(
        sender,
        Substitute.For<IEmbeddingService>(),
        Substitute.For<IDbContext>());
}
