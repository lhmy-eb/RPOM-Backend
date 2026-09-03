using System.Text.Json;
using FluentAssertions;
using Rpom.Infrastructure.Ai.Chat;
using Rpom.Infrastructure.Ai.Chat.ReportTools;

namespace Rpom.Application.Tests.Ai;

public class AssistantReportToolPayloadTests
{
    [Fact]
    public void Create_EmitsMetadataWithoutChangingTheRequestedPage()
    {
        AssistantReportToolPayloadResult result = AssistantReportToolPayload.Create(
            "r1",
            new { fromDate = "2026-09-01", toDate = "2026-09-03" },
            "TicketInvoice.ClosedAt",
            null,
            new { totalRevenue = 300m },
            new { },
            new[] { new { ticketId = 68L }, new { ticketId = 69L } },
            pageNumber: 1,
            pageSize: 2,
            totalCount: 3);

        result.Error.Should().BeNull();
        result.Data!.ReturnedCount.Should().Be(2);
        result.Data.IsTruncated.Should().BeTrue();
        result.Data.NextPageNumber.Should().Be(2);
        result.Data.FiltersApplied.GetProperty("fromDate").GetString().Should().Be("2026-09-01");
        result.Data.Rows.EnumerateArray().Select(row => row.GetProperty("ticketId").GetInt64())
            .Should().Equal(68L, 69L);
    }

    [Fact]
    public void Create_ReturnsPageTooLargeInsteadOfTrimmingAPagedSource()
    {
        var rows = new[]
        {
            new { id = 1, text = new string('x', 9_000) },
            new { id = 2, text = new string('x', 9_000) },
        };

        AssistantReportToolPayloadResult result = AssistantReportToolPayload.Create(
            "r1", new { }, "TicketInvoice.ClosedAt", null,
            new { total = 2 }, new { }, rows, 1, 2, 2);

        result.Data.Should().BeNull();
        result.Error!.Error.Should().Be("page_too_large");
        result.Json.Should().Contain("suggestedPageSize");
    }

    [Fact]
    public void ExistingOperationalPayload_KeepsItsOriginalDataContract()
    {
        AssistantToolPayloadResult result = AssistantToolPayload.Create(
            "r1", new { total = 1 }, new { byStatus = Array.Empty<object>() },
            new[] { new { id = 1 } }, 1, 1);

        using JsonDocument document = JsonDocument.Parse(result.Json);
        string[] propertyNames = document.RootElement.GetProperty("data")
            .EnumerateObject()
            .Select(property => property.Name)
            .ToArray();

        propertyNames.Should().Equal(
            "summary", "breakdowns", "rows", "returnedCount", "totalCount", "isTruncated");
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 201)]
    public void Create_RejectsInvalidPaging(int pageNumber, int pageSize)
    {
        AssistantReportToolPayloadResult result = AssistantReportToolPayload.Create(
            "r1", new { }, "TicketInvoice.ClosedAt", null,
            new { }, new { }, Array.Empty<object>(), pageNumber, pageSize, 0);

        result.Data.Should().BeNull();
        result.Error!.Error.Should().Be("invalid_arguments");
    }
}
