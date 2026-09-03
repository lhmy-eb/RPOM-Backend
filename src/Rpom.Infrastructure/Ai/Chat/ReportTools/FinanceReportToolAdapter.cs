using System.Text.Json;
using MediatR;
using Rpom.Application.CashDocuments.ListCashDocuments;
using Rpom.Application.Reports;
using Rpom.Application.Reports.ShiftReport;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;

namespace Rpom.Infrastructure.Ai.Chat.ReportTools;

internal sealed class FinanceReportToolAdapter(ISender sender)
{
    public async Task<AssistantToolExecution> GetShiftSessionsAsync<TFilters>(
        ReportFilter filter,
        long? cashDrawerSessionId,
        string? staffSearch,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<ShiftReport.Response>> result = await sender.Send(
            new ShiftReport.Query(filter), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        IEnumerable<ShiftReport.Response> filtered = result.Value;
        if (cashDrawerSessionId.HasValue)
        {
            filtered = filtered.Where(row => row.CashDrawerSessionId == cashDrawerSessionId.Value);
        }

        if (!string.IsNullOrWhiteSpace(staffSearch))
        {
            filtered = filtered.Where(row =>
                Contains(row.OpenedByStaffName, staffSearch)
                || Contains(row.ClosedByStaffName, staffSearch));
        }

        ShiftReport.Response[] rows = filtered.ToArray();
        var summary = new
        {
            totalSessions = rows.Length,
            totalBills = rows.Sum(row => row.TotalBills),
            totalRevenue = rows.Sum(row => row.TotalRevenue),
            cashRevenue = rows.Sum(row => row.CashRevenue),
            qrRevenue = rows.Sum(row => row.QrRevenue),
            totalReceive = rows.Sum(row => row.TotalReceive),
            totalPayment = rows.Sum(row => row.TotalPayment),
            totalVariance = rows.Sum(row => row.Variance ?? 0m),
        };
        return Paged(rows, filtersApplied, "CashDrawerSession.ClosedAt", summary,
            pageNumber, pageSize, toolResults, rid);
    }

    public async Task<AssistantToolExecution> GetCashDocumentsAsync<TFilters>(
        DateOnly fromDate,
        DateOnly toDate,
        int? counterId,
        long? cashDrawerSessionId,
        string? direction,
        string status,
        long? documentId,
        string? documentCode,
        int? documentTypeId,
        string? partySearch,
        decimal? minAmount,
        decimal? maxAmount,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<ListCashDocuments.Response>> result = await sender.Send(
            new ListCashDocuments.Query(
                cashDrawerSessionId,
                counterId,
                direction,
                fromDate,
                toDate,
                status == "ALL" ? null : status),
            cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        IEnumerable<ListCashDocuments.Response> filtered = result.Value;
        if (documentId.HasValue)
        {
            filtered = filtered.Where(row => row.DocumentId == documentId.Value);
        }

        if (!string.IsNullOrWhiteSpace(documentCode))
        {
            filtered = filtered.Where(row => row.Code.Equals(documentCode, StringComparison.OrdinalIgnoreCase));
        }

        if (documentTypeId.HasValue)
        {
            filtered = filtered.Where(row => row.DocumentTypeId == documentTypeId.Value);
        }

        if (!string.IsNullOrWhiteSpace(partySearch))
        {
            filtered = filtered.Where(row => Contains(row.PartyName, partySearch));
        }

        if (minAmount.HasValue)
        {
            filtered = filtered.Where(row => row.Amount >= minAmount.Value);
        }

        if (maxAmount.HasValue)
        {
            filtered = filtered.Where(row => row.Amount <= maxAmount.Value);
        }

        ListCashDocuments.Response[] rows = filtered.ToArray();
        decimal totalReceive = rows
            .Where(row => row.Direction == DocumentDirection.Receive)
            .Sum(row => row.Amount);
        decimal totalPayment = rows
            .Where(row => row.Direction == DocumentDirection.Payment)
            .Sum(row => row.Amount);
        var summary = new
        {
            totalDocuments = rows.Length,
            totalReceive,
            totalPayment,
            netCashMovement = totalReceive - totalPayment,
        };
        return Paged(rows, filtersApplied, "Document.DocumentDate", summary,
            pageNumber, pageSize, toolResults, rid);
    }

    private static AssistantToolExecution Paged<TRow, TFilters, TSummary>(
        IReadOnlyList<TRow> rows,
        TFilters filtersApplied,
        string timeBasis,
        TSummary summary,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid)
    {
        long offset = (long)(pageNumber - 1) * pageSize;
        IReadOnlyList<TRow> page = offset >= rows.Count
            ? []
            : rows.Skip((int)offset).Take(pageSize).ToArray();
        AssistantReportToolPayloadResult payload = AssistantReportToolPayload.Create(
            $"r{rid + 1}", filtersApplied, timeBasis, null,
            summary, new { }, page, pageNumber, pageSize, rows.Count);
        return Complete(payload, toolResults, rid);
    }

    private static bool Contains(string? value, string search) =>
        value?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true;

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
        new(payload.Json, AiToolCallStatus.Error,
            AssistantToolDispatcher.BoundErrorMessage(payload.Error?.Message), rid);
}
