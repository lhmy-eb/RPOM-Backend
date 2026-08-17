using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Documents;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Application.CashDrawers;

internal static class CashDrawerFinancialCalculator
{
    internal sealed record Calculation(
        int TotalBills,
        decimal TotalRevenue,
        decimal CashRevenue,
        decimal QrRevenue,
        decimal TotalReceive,
        decimal TotalPayment,
        decimal ExpectedClosingCash);

    internal static async Task<Calculation> CalculateAsync(
        IDbContext db,
        CashDrawerSession session,
        DateTime endTime,
        CancellationToken ct)
    {
        var invoices = await db.TicketInvoices
            .Where(i => i.CounterId == session.CounterId
                && i.ClosedAt >= session.OpenedAt
                && i.ClosedAt <= endTime)
            .Select(i => new { i.TicketId, i.TotalAmount })
            .ToListAsync(ct);

        var ticketIds = invoices.Select(i => i.TicketId).ToList();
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
        decimal totalRevenue = invoices.Sum(i => i.TotalAmount);
        decimal expectedClosingCash = session.OpeningCash + cashRevenue + totalReceive - totalPayment;

        return new Calculation(
            invoices.Count,
            totalRevenue,
            cashRevenue,
            qrRevenue,
            totalReceive,
            totalPayment,
            expectedClosingCash);
    }
}
