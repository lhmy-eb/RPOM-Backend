using System.Globalization;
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

    public async Task<AssistantToolExecution> GetBreakdownAsync<TFilters>(
        ReportFilter filter,
        TFilters filtersApplied,
        string seriesType,
        string groupBy,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        string handlerGroupBy = seriesType == "BREAKDOWN" && groupBy is "HOUR" or "COUNTER" or "AREA" or "SHIFT"
            ? groupBy.ToLowerInvariant()
            : "day";
        Result<RevenueReport.Response> result = await sender.Send(
            new RevenueReport.Query(filter, handlerGroupBy), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        RevenueReport.Response response = result.Value;
        if (groupBy == "AUTO")
        {
            AssistantReportToolPayloadResult? lastFailure = null;
            foreach (string effectiveGroupBy in new[] { "DAY", "WEEK", "MONTH", "YEAR" })
            {
                IReadOnlyList<object> completeRows = SeriesRows(response, filter, seriesType, effectiveGroupBy);
                if (completeRows.Count > AssistantToolPayload.MaximumRowLimit)
                {
                    continue;
                }

                AssistantReportToolPayloadResult candidate = AssistantReportToolPayload.Create(
                    $"r{rid + 1}", filtersApplied, "TicketInvoice.ClosedAt", null,
                    ScalarSummary(response), new { }, completeRows,
                    1, Math.Max(1, completeRows.Count), completeRows.Count, "AUTO", effectiveGroupBy);
                if (candidate.Error is null)
                {
                    return Complete(candidate, toolResults, rid);
                }

                lastFailure = candidate;
            }

            return Failure(lastFailure ?? AssistantReportToolPayload.PayloadTooLarge(), rid);
        }

        IReadOnlyList<object> allRows = SeriesRows(response, filter, seriesType, groupBy);
        long offset = (long)(pageNumber - 1) * pageSize;
        IReadOnlyList<object> page = offset >= allRows.Count
            ? []
            : allRows.Skip((int)offset).Take(pageSize).ToArray();
        AssistantReportToolPayloadResult payload = AssistantReportToolPayload.Create(
            $"r{rid + 1}", filtersApplied, "TicketInvoice.ClosedAt", null,
            ScalarSummary(response), new { }, page,
            pageNumber, pageSize, allRows.Count, groupBy, groupBy);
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

    private static IReadOnlyList<object> SeriesRows(
        RevenueReport.Response response,
        ReportFilter filter,
        string seriesType,
        string groupBy)
    {
        if (seriesType == "BREAKDOWN")
        {
            IReadOnlyList<RevenueReport.BreakdownRow> rows = groupBy == "DAY"
                ? response.Breakdown
                : AggregateBreakdown(response.Breakdown, groupBy);
            return rows.Cast<object>().ToArray();
        }

        IReadOnlyList<RevenueReport.TrendPoint> trend = groupBy == "DAY"
            ? response.RevenueTrend
            : AggregateTrend(response.RevenueTrend, filter, groupBy);
        return trend.Cast<object>().ToArray();
    }

    private static IReadOnlyList<RevenueReport.BreakdownRow> AggregateBreakdown(
        IReadOnlyList<RevenueReport.BreakdownRow> rows,
        string groupBy) =>
        rows
            .Select(row => new
            {
                Row = row,
                Date = DateOnly.ParseExact(row.Label, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            })
            .GroupBy(entry => GroupLabel(entry.Date, groupBy))
            .OrderBy(group => group.Min(entry => entry.Date))
            .Select(group =>
            {
                int billCount = group.Sum(entry => entry.Row.BillCount);
                decimal totalRevenue = group.Sum(entry => entry.Row.TotalRevenue);
                return new RevenueReport.BreakdownRow(
                    group.Key,
                    totalRevenue,
                    group.Sum(entry => entry.Row.TotalSubtotal),
                    group.Sum(entry => entry.Row.TotalDiscount),
                    group.Sum(entry => entry.Row.TotalServiceCharge),
                    group.Sum(entry => entry.Row.TotalVat),
                    billCount == 0 ? 0m : totalRevenue / billCount,
                    billCount,
                    group.Sum(entry => entry.Row.TotalGuests),
                    group.Sum(entry => entry.Row.CashAmount),
                    group.Sum(entry => entry.Row.QrAmount),
                    group.Sum(entry => entry.Row.TotalPaidAmount),
                    billCount == 0
                        ? 0m
                        : group.Sum(entry => entry.Row.AverageServiceDurationMinutes * entry.Row.BillCount) / billCount);
            })
            .ToArray();

    private static IReadOnlyList<RevenueReport.TrendPoint> AggregateTrend(
        IReadOnlyList<RevenueReport.TrendPoint> rows,
        ReportFilter filter,
        string groupBy)
    {
        DateOnly from = filter.ResolveFromDate(DateTime.UtcNow);
        return rows
            .Select((row, index) => new { Row = row, Date = from.AddDays(index) })
            .GroupBy(entry => GroupLabel(entry.Date, groupBy))
            .OrderBy(group => group.Min(entry => entry.Date))
            .Select(group => new RevenueReport.TrendPoint(
                group.Key,
                group.Sum(entry => entry.Row.CurrentRevenue),
                group.Sum(entry => entry.Row.PreviousRevenue)))
            .ToArray();
    }

    private static string GroupLabel(DateOnly date, string groupBy)
    {
        DateTime value = date.ToDateTime(TimeOnly.MinValue);
        return groupBy switch
        {
            "WEEK" => $"{ISOWeek.GetYear(value)}-W{ISOWeek.GetWeekOfYear(value):00}",
            "MONTH" => date.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            "YEAR" => date.ToString("yyyy", CultureInfo.InvariantCulture),
            _ => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
    }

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
