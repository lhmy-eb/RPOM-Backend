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
    ///     Inclusive lower bound — 00:00:00 UTC of <see cref="FromDate" />.
    /// </summary>
    public DateTime ResolveFrom(DateTime utcNow, int defaultDaysBack = 30) =>
        StartOfDayUtc(FromDate ?? utcNow.AddDays(-defaultDaysBack));

    /// <summary>
    ///     Inclusive upper bound — the last tick of <see cref="ToDate" />'s day.
    ///     <para>
    ///         Both bounds are dates, not instants: the API contract is yyyy-MM-dd, so "15/08" means
    ///         the whole of 15 August. Taking a supplied ToDate at face value made it 00:00:00 — the
    ///         moment the day BEGINS — which dropped that day from every report. A single-day range
    ///         then returned nothing at all, and a multi-day range silently lost its last day.
    ///     </para>
    /// </summary>
    public DateTime ResolveTo(DateTime utcNow) =>
        StartOfDayUtc(ToDate ?? utcNow).AddDays(1).AddTicks(-1);

    /// <summary>
    ///     Npgsql rejects a DateTime whose Kind is Unspecified when writing a timestamptz parameter,
    ///     so the Kind is stamped here rather than trusted from the caller's model binding.
    /// </summary>
    private static DateTime StartOfDayUtc(DateTime value) =>
        DateTime.SpecifyKind(value.Date, DateTimeKind.Utc);
}
