using System.Text;
using System.Text.Json;
using FluentAssertions;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Ai.Chat;

namespace Rpom.Application.Tests.Ai;

public class AssistantToolPayloadTests
{
    [Fact]
    public void Create_UsesDefaultLimitAndDescribesTheFullResultSet()
    {
        var rows = Enumerable.Range(1, 30).Select(i => new { Sequence = i }).ToList();

        AssistantToolPayloadResult output = AssistantToolPayload.Create(
            "r1", new { total = 30 }, new { byStatus = new[] { new { status = "DONE", count = 30 } } }, rows, 30);

        output.Error.Should().BeNull();
        output.Data!.ReturnedCount.Should().Be(25);
        output.Data.TotalCount.Should().Be(30);
        output.Data.IsTruncated.Should().BeTrue();
        output.Data.Rows.EnumerateArray().Select(row => row.GetProperty("sequence").GetInt32())
            .Should().Equal(Enumerable.Range(1, 25));
        JsonDocument.Parse(output.Json).RootElement.GetProperty("resultId").GetString().Should().Be("r1");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(200)]
    public void Create_AcceptsEachBoundaryOfTheRequestedLimit(int requestedLimit)
    {
        var rows = Enumerable.Range(1, 250).Select(i => new { Sequence = i }).ToList();

        AssistantToolPayloadResult output = AssistantToolPayload.Create(
            "r2", new { total = 250 }, new { byStatus = Array.Empty<object>() }, rows, 250, requestedLimit);

        output.Error.Should().BeNull();
        output.Data!.ReturnedCount.Should().Be(requestedLimit);
        output.Data.TotalCount.Should().Be(250);
        output.Data.IsTruncated.Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void Create_ReturnsStableValidationErrorForAnOutOfRangeLimit(int requestedLimit)
    {
        AssistantToolPayloadResult output = AssistantToolPayload.Create(
            "r3", new { total = 1 }, new { byStatus = Array.Empty<object>() }, new[] { new { sequence = 1 } }, 1, requestedLimit);

        output.Data.Should().BeNull();
        output.Json.Should().Be("""{"error":"invalid_arguments","code":"validation.invalid_range","message":"limit must be between 1 and 200","type":"VALIDATION"}""");
    }

    [Fact]
    public void Create_TrimsOnlyTailRowsToFitUtf8LimitWhilePreservingAggregates()
    {
        var summary = new { dateBasis = "sentAt", totalQuantity = 500 };
        var breakdowns = new { byStatus = new[] { new { status = "DONE", quantity = 500 } } };
        var rows = Enumerable.Range(1, 500)
            .Select(i => new { sequence = i, note = new string('á', 100) })
            .ToList();

        AssistantToolPayloadResult output = AssistantToolPayload.Create("r4", summary, breakdowns, rows, 500, 200);

        output.Error.Should().BeNull();
        Encoding.UTF8.GetByteCount(output.Json).Should().BeLessThanOrEqualTo(16 * 1024);
        output.Data!.ReturnedCount.Should().BeLessThan(200);
        output.Data.TotalCount.Should().Be(500);
        output.Data.IsTruncated.Should().BeTrue();
        output.Data.Rows.EnumerateArray().Select(row => row.GetProperty("sequence").GetInt32())
            .Should().Equal(Enumerable.Range(1, output.Data.ReturnedCount));
        output.Data.Summary.GetRawText().Should().Be(JsonSerializer.Serialize(summary));
        output.Data.Breakdowns.GetRawText().Should().Be(JsonSerializer.Serialize(breakdowns));
    }

    [Fact]
    public void Create_ReportsFinalCountsWhenTheRequestedLimitAloneTruncatesRows()
    {
        var rows = Enumerable.Range(1, 2).Select(i => new { sequence = i }).ToList();

        AssistantToolPayloadResult output = AssistantToolPayload.Create(
            "r5", new { total = 5 }, new { byStatus = Array.Empty<object>() }, rows, 5, 1);

        output.Data!.ReturnedCount.Should().Be(1);
        output.Data.TotalCount.Should().Be(5);
        output.Data.IsTruncated.Should().BeTrue();
    }

    [Fact]
    public void Create_NeverReturnsMoreRowsThanTheDeclaredFullResultCount()
    {
        var rows = Enumerable.Range(1, 5).Select(i => new { sequence = i }).ToList();

        AssistantToolPayloadResult output = AssistantToolPayload.Create(
            "r-count", new { total = 2 }, new { byStatus = Array.Empty<object>() }, rows, 2, 200);

        output.Error.Should().BeNull();
        output.Data!.ReturnedCount.Should().Be(2);
        output.Data.TotalCount.Should().Be(2);
        output.Data.IsTruncated.Should().BeFalse();
        output.Data.Rows.EnumerateArray().Select(row => row.GetProperty("sequence").GetInt32()).Should().Equal(1, 2);
        Encoding.UTF8.GetByteCount(output.Json).Should().BeLessThanOrEqualTo(16 * 1024);
    }

    [Fact]
    public void Create_ReturnsNoRowsWhenTheDeclaredFullResultCountIsZero()
    {
        AssistantToolPayloadResult output = AssistantToolPayload.Create(
            "r-zero", new { total = 0 }, new { byStatus = Array.Empty<object>() },
            new[] { new { sequence = 1 } }, 0, 1);

        output.Error.Should().BeNull();
        output.Data!.ReturnedCount.Should().Be(0);
        output.Data.TotalCount.Should().Be(0);
        output.Data.IsTruncated.Should().BeFalse();
        output.Data.Rows.GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void Create_ReturnsStableValidationErrorForANegativeTotalCount()
    {
        AssistantToolPayloadResult output = AssistantToolPayload.Create(
            "r-negative", new { total = -1 }, new { byStatus = Array.Empty<object>() },
            Array.Empty<object>(), -1, 1);

        output.Data.Should().BeNull();
        output.Json.Should().Be("""{"error":"invalid_arguments","code":"validation.invalid_total_count","message":"totalCount must not be negative","type":"VALIDATION"}""");
    }

    [Fact]
    public void Create_ReturnsPayloadTooLargeWithoutAlteringAggregatesWhenZeroRowsCannotFit()
    {
        AssistantToolPayloadResult output = AssistantToolPayload.Create(
            "r6",
            new { explanation = new string('á', 9_000) },
            new { byStatus = Array.Empty<object>() },
            new[] { new { sequence = 1 } },
            1,
            1);

        output.Data.Should().BeNull();
        output.Error!.Error.Should().Be("payload_too_large");
        Encoding.UTF8.GetByteCount(output.Json).Should().BeLessThanOrEqualTo(16 * 1024);
    }

    [Fact]
    public void ErrorFactories_UseStableMachineReadableShapes()
    {
        AssistantToolPayload.InvalidArguments("validation.invalid_range", "fromDate must be on or before toDate").Json
            .Should().Be("""{"error":"invalid_arguments","code":"validation.invalid_range","message":"fromDate must be on or before toDate","type":"VALIDATION"}""");
        AssistantToolPayload.PermissionDenied("report:item_consumption").Json
            .Should().Be("""{"error":"permission_denied","code":"report:item_consumption","message":"This tool requires report:item_consumption","type":"AUTHORIZATION"}""");
        AssistantToolPayload.QueryFailure(new Error("SalesOperations.InvalidArguments", "limit must be between 1 and 200", ErrorType.Validation)).Json
            .Should().Be("""{"error":"query_failed","code":"SalesOperations.InvalidArguments","message":"limit must be between 1 and 200","type":"VALIDATION"}""");
        AssistantToolPayload.UnknownTool("notARealTool").Json
            .Should().Be("""{"error":"unknown_tool","code":"tool.unknown","message":"Unknown tool: notARealTool","type":"VALIDATION"}""");
        AssistantToolPayload.ToolExecutionFailed("tool_execution_failed", "Tool execution failed").Json
            .Should().Be("""{"error":"tool_execution_failed","code":"tool_execution_failed","message":"Tool execution failed","type":"FAILURE"}""");
    }

    [Fact]
    public void ErrorFactories_KeepTheirSerializedOutputWithinThePayloadCeiling()
    {
        AssistantToolPayloadResult output = AssistantToolPayload.ToolExecutionFailed(
            new string('c', 20_000),
            new string('m', 20_000));

        output.Error!.Error.Should().Be("payload_too_large");
        Encoding.UTF8.GetByteCount(output.Json).Should().BeLessThanOrEqualTo(16 * 1024);
    }
}
