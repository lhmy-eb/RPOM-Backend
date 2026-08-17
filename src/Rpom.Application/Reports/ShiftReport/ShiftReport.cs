using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.CashDrawers;
using Rpom.Application.Reports;
using Rpom.Domain.Common;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Application.Reports.ShiftReport;

public static class ShiftReport
{
    public sealed record Query(ReportFilter Filter) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        long CashDrawerSessionId,
        int CounterId, string CounterName,
        int ShiftId, string ShiftName,
        string? OpenedByStaffName,
        string? ClosedByStaffName,
        DateTime OpenedAt,
        DateTime? ClosedAt,
        decimal OpeningCash,
        decimal? ExpectedClosingCash,
        decimal? ActualClosingCash,
        decimal? Variance,
        int TotalBills,
        decimal TotalRevenue,
        decimal CashRevenue,
        decimal QrRevenue,
        decimal TotalReceive,
        decimal TotalPayment);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query q, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var from = q.Filter.ResolveFrom(now, defaultDaysBack: 7);
            var to = q.Filter.ResolveTo(now);

            var query = db.CashDrawerSessions
                .Include(d => d.Counter)
                .Include(d => d.Shift)
                .Include(d => d.OpenedByStaff)
                .Include(d => d.ClosedByStaff)
                .Where(d => d.Status == CashDrawerStatus.Closed && d.ClosedAt >= from && d.ClosedAt <= to);

            if (q.Filter.CounterId.HasValue)
                query = query.Where(d => d.CounterId == q.Filter.CounterId.Value);
            if (q.Filter.ShiftId.HasValue)
                query = query.Where(d => d.ShiftId == q.Filter.ShiftId.Value);

            var sessions = await query.OrderByDescending(d => d.ClosedAt).ToListAsync(ct);

            var result = new List<Response>();
            foreach (var s in sessions)
            {
                var financials = await CashDrawerFinancialCalculator.CalculateAsync(
                    db, s, s.ClosedAt ?? DateTime.MaxValue, ct);
                decimal? variance = s.ActualClosingCash.HasValue
                    ? s.ActualClosingCash.Value - financials.ExpectedClosingCash
                    : null;

                result.Add(new Response(
                    s.Id, s.CounterId, s.Counter.Name,
                    s.ShiftId, s.Shift.Name,
                    s.OpenedByStaff?.FullName,
                    s.ClosedByStaff?.FullName,
                    s.OpenedAt, s.ClosedAt,
                    s.OpeningCash, financials.ExpectedClosingCash,
                    s.ActualClosingCash, variance,
                    financials.TotalBills, financials.TotalRevenue,
                    financials.CashRevenue, financials.QrRevenue,
                    financials.TotalReceive, financials.TotalPayment));
            }

            return Result.Success<IReadOnlyList<Response>>(result);
        }
    }
}
