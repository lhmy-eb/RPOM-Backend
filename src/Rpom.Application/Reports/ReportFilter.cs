using Rpom.Application.Common;

namespace Rpom.Application.Reports;

/// <summary>
///     Shared filter parameters for all report queries.
///     Only input params — not a response DTO, so sharing is fine per CLAUDE.md §2.
/// </summary>
public sealed record ReportFilter(
    DateTime? FromDate,
    DateTime? ToDate,
    int? CounterId,
    int? AreaId,
    int? ShiftId,
    int? CategoryId)
{
    /// <summary>
    ///     The first business day in range. The API contract is <c>yyyy-MM-dd</c>, so a supplied value
    ///     is already a bare Vietnamese calendar date; only the default has to be derived from the clock.
    /// </summary>
    public DateOnly ResolveFromDate(DateTime utcNow, int defaultDaysBack = 30) =>
        FromDate is { } f ? DateOnly.FromDateTime(f) : VietnamTime.DateOf(utcNow).AddDays(-defaultDaysBack);

    /// <summary>The last business day in range, inclusive.</summary>
    public DateOnly ResolveToDate(DateTime utcNow) =>
        ToDate is { } t ? DateOnly.FromDateTime(t) : VietnamTime.DateOf(utcNow);

    /// <summary>
    ///     Inclusive lower bound as an instant — 00:00 Vietnam time on <see cref="ResolveFromDate" />.
    /// </summary>
    public DateTime ResolveFrom(DateTime utcNow, int defaultDaysBack = 30) =>
        VietnamTime.StartOfDayUtc(ResolveFromDate(utcNow, defaultDaysBack));

    /// <summary>
    ///     Inclusive upper bound as an instant — the last tick before midnight Vietnam time.
    ///     <para>
    ///         Both bounds are dates, not instants: the API contract is yyyy-MM-dd, so "15/08" means
    ///         the whole of 15 August. Taking a supplied ToDate at face value made it 00:00:00 — the
    ///         moment the day BEGINS — which dropped that day from every report. A single-day range
    ///         then returned nothing at all, and a multi-day range silently lost its last day.
    ///     </para>
    ///     <para>
    ///         The day is a VIETNAMESE day. Anchoring it to 00:00 UTC instead made "doanh thu 30/08"
    ///         mean 30/08 07:00 → 31/08 07:00 local, so every bill closed between midnight and 7am —
    ///         hours a restaurant is still selling — landed in the previous day's report.
    ///     </para>
    /// </summary>
    public DateTime ResolveTo(DateTime utcNow) =>
        VietnamTime.StartOfDayUtc(ResolveToDate(utcNow).AddDays(1)).AddTicks(-1);
}
