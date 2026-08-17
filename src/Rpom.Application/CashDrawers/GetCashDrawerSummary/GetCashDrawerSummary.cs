using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;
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

            // C1: Dùng ClosedAt cho session đã đóng thay vì DateTime.UtcNow
            DateTime endTime = session.ClosedAt ?? DateTime.UtcNow;

            var tickets = await db.TicketInvoices
                .Where(t => t.CounterId == session.CounterId
                    && t.ClosedAt >= session.OpenedAt
                    && t.ClosedAt <= endTime)
                .ToListAsync(ct);

            var ticketIds = tickets.Select(t => t.TicketId).ToList();

            int openTicketCount = await db.Tickets
                .CountAsync(t => t.CounterId == session.CounterId && t.Status == TicketStatus.Open, ct);

            var payments = ticketIds.Count > 0
                ? await db.TicketPaymentDetails
                    .Where(p => ticketIds.Contains(p.TicketId) && p.Status == TicketPaymentStatus.Success)
                    .Join(db.PaymentMethods, p => p.PaymentMethodId, m => m.Id,
                        (p, m) => new { m.Code, p.Amount })
                    .ToListAsync(ct)
                : [];

            decimal totalReceive = await db.Receives
                .Where(r => r.CashDrawerSessionId == session.Id
                    && r.Document.Status == DocumentStatus.Active)
                .SumAsync(r => (decimal?)r.Amount, ct) ?? 0m;

            decimal totalPayment = await db.Payments
                .Where(p => p.CashDrawerSessionId == session.Id
                    && p.Document.Status == DocumentStatus.Active)
                .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;

            decimal cashRevenue = payments
                .Where(p => p.Code == PaymentMethodCodes.Cash)
                .Sum(p => p.Amount);
            decimal qrRevenue = payments
                .Where(p => p.Code == PaymentMethodCodes.Qr)
                .Sum(p => p.Amount);
            decimal totalRevenue = tickets.Sum(t => t.TotalAmount);

            // C2: Dùng giá trị ExpectedClosingCash đã lưu cho session CLOSED
            decimal expectedClosingCash;
            if (session.Status == CashDrawerStatus.Closed && session.ExpectedClosingCash.HasValue)
            {
                expectedClosingCash = session.ExpectedClosingCash.Value;
            }
            else
            {
                expectedClosingCash = session.OpeningCash + cashRevenue + totalReceive - totalPayment;
            }

            return Result.Success(new Response(
                session.Id,
                session.CounterId,
                session.Counter.Name,
                session.ShiftId,
                session.Shift.Name,
                session.OpenedByStaff.FullName,
                session.OpenedAt,
                session.OpeningCash,
                tickets.Count,
                openTicketCount,
                totalRevenue,
                cashRevenue,
                qrRevenue,
                totalReceive,
                totalPayment,
                expectedClosingCash));
        }
    }
}
