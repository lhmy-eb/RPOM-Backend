using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.CashDrawers;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Application.CashDrawers.GetCashDrawerSummary;

/// <summary>
///     Lấy tổng quan tài chính cho một CashDrawerSession (cả OPEN và CLOSED).
///     Dùng cho màn hình review trước khi ra ca.
/// </summary>
public static class GetCashDrawerSummary
{
    public sealed record Query(long CashDrawerSessionId) : IQuery<Response>;

    public sealed record Response(
        long CashDrawerSessionId,
        int CounterId,
        string CounterName,
        int ShiftId,
        string ShiftName,
        string OpenedByStaffName,
        DateTime OpenedAt,
        decimal OpeningCash,
        int TotalBills,
        int OpenTicketCount,
        decimal TotalRevenue,
        decimal CashRevenue,
        decimal QrRevenue,
        decimal TotalReceive,
        decimal TotalPayment,
        decimal ExpectedClosingCash);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var session = await db.CashDrawerSessions
                .Include(x => x.Counter)
                .Include(x => x.Shift)
                .Include(x => x.OpenedByStaff)
                .FirstOrDefaultAsync(x => x.Id == request.CashDrawerSessionId, ct);

            if (session is null)
                return Result.Failure<Response>(CashDrawerErrors.NotFound);

            DateTime endTime = session.ClosedAt ?? DateTime.UtcNow;
            var financials = await CashDrawerFinancialCalculator.CalculateAsync(db, session, endTime, ct);

            int openTicketCount = await db.Tickets
                .CountAsync(t => t.CounterId == session.CounterId && t.Status == TicketStatus.Open, ct);

            return Result.Success(new Response(
                session.Id,
                session.CounterId,
                session.Counter.Name,
                session.ShiftId,
                session.Shift.Name,
                session.OpenedByStaff.FullName,
                session.OpenedAt,
                session.OpeningCash,
                financials.TotalBills,
                openTicketCount,
                financials.TotalRevenue,
                financials.CashRevenue,
                financials.QrRevenue,
                financials.TotalReceive,
                financials.TotalPayment,
                financials.ExpectedClosingCash));
        }
    }
}
