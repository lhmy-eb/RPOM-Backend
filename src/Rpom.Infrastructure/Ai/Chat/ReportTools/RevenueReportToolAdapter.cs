using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using Rpom.Application.Reports;
using Rpom.Application.Reports.DetailedRevenueReport;
using Rpom.Application.Reports.RevenueReport;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Infrastructure.Ai.Chat.ReportTools;

internal sealed class RevenueReportToolAdapter(ISender sender)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public async Task<AssistantToolExecution> GetSummaryAsync<TFilters>(
        ReportFilter filter,
        ReportFilter? comparisonFilter,
        TFilters filtersApplied,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<RevenueReport.Response> current = await sender.Send(
            new RevenueReport.Query(filter, "day"), cancellationToken);
        if (current.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(current.Error), rid);
        }

        JsonObject summary = ScalarSummary(current.Value);
        if (comparisonFilter is not null)
        {
            Result<RevenueReport.Response> comparison = await sender.Send(
                new RevenueReport.Query(comparisonFilter, "day"), cancellationToken);
            if (comparison.IsFailure)
            {
                return Failure(AssistantReportToolPayload.QueryFailure(comparison.Error), rid);
            }

            summary["explicitComparison"] = new JsonObject
            {
                ["summary"] = ScalarSummary(comparison.Value),
                ["deltas"] = BuildDeltas(current.Value, comparison.Value),
            };
        }

        AssistantReportToolPayloadResult payload = AssistantReportToolPayload.Create(
            $"r{rid + 1}", filtersApplied, "TicketInvoice.ClosedAt", null,
            summary, new { }, Array.Empty<object>(), 1, 1, 0);
        return Complete(payload, toolResults, rid);
    }

    public async Task<AssistantToolExecution> GetBillsAsync<TFilters>(
        ReportFilter filter,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<DetailedRevenueReport.Response> result = await sender.Send(
            new DetailedRevenueReport.Query(filter, pageNumber, pageSize), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        DetailedRevenueReport.Response response = result.Value;
        AssistantReportToolPayloadResult payload = AssistantReportToolPayload.Create(
            $"r{rid + 1}", filtersApplied, "TicketInvoice.ClosedAt", null,
            response.Summary, new { }, response.Bills,
            response.PageNumber, response.PageSize, response.TotalCount);
        return Complete(payload, toolResults, rid);
    }

    private static JsonObject ScalarSummary(RevenueReport.Response response)
    {
        JsonObject summary = JsonSerializer.SerializeToNode(response, JsonOptions)!.AsObject();
        summary.Remove("breakdown");
        summary.Remove("revenueTrend");
        return summary;
    }

    private static JsonObject BuildDeltas(
        RevenueReport.Response current,
        RevenueReport.Response comparison) => new()
        {
            ["totalRevenue"] = Delta(current.TotalRevenue, comparison.TotalRevenue),
            ["billCount"] = Delta(current.BillCount, comparison.BillCount),
            ["averageBill"] = Delta(current.AverageBill, comparison.AverageBill),
            ["totalGuests"] = Delta(current.TotalGuests, comparison.TotalGuests),
            ["totalItemsSold"] = Delta(current.TotalItemsSold, comparison.TotalItemsSold),
            ["totalDiscount"] = Delta(current.TotalDiscount, comparison.TotalDiscount),
            ["totalServiceCharge"] = Delta(current.TotalServiceCharge, comparison.TotalServiceCharge),
            ["totalVat"] = Delta(current.TotalVat, comparison.TotalVat),
            ["totalPaidAmount"] = Delta(current.TotalPaidAmount, comparison.TotalPaidAmount),
            ["totalReceive"] = Delta(current.TotalReceive, comparison.TotalReceive),
            ["totalPayment"] = Delta(current.TotalPayment, comparison.TotalPayment),
        };

    private static JsonObject Delta(decimal current, decimal comparison) => new()
    {
        ["absolute"] = current - comparison,
        ["percentage"] = comparison == 0m
            ? null
            : (current - comparison) / comparison * 100m,
    };

    private static AssistantToolExecution Complete(
        AssistantReportToolPayloadResult payload,
        Dictionary<string, JsonElement> toolResults,
        int rid)
    {
        if (payload.Error is not null)
        {
            return Failure(payload, rid);
        }

        int nextRid = rid + 1;
        toolResults[$"r{nextRid}"] = JsonDocument.Parse(payload.Json)
            .RootElement.GetProperty("data").Clone();
        return new AssistantToolExecution(payload.Json, AiToolCallStatus.Success, null, nextRid);
    }

    private static AssistantToolExecution Failure(AssistantReportToolPayloadResult payload, int rid) =>
        new(
            payload.Json,
            AiToolCallStatus.Error,
            AssistantToolDispatcher.BoundErrorMessage(payload.Error?.Message),
            rid);
}
