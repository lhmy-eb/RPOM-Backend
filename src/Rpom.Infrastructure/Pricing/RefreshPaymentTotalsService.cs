using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Pricing;

internal sealed class RefreshPaymentTotalsService(IDbContext dbContext, IDateTimeProvider clock)
    : IRefreshPaymentTotalsService
{
    public async Task RefreshAsync(long ticketId, CancellationToken ct)
    {
        Ticket ticket = await dbContext.Tickets.FirstAsync(t => t.Id == ticketId, ct);

        decimal paid = await dbContext.TicketPaymentDetails
            .Where(p => p.TicketId == ticketId && p.Status == TicketPaymentStatus.Success)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;

        // Cash handed back to the customer over the ticket's whole life: change from an
        // overpayment AND refunds of an overpaid bill. Both are negative payment rows, so one sum
        // covers them. Derived rather than assigned per-transaction so it stays correct when a
        // bill is settled in several payments, when the last payment is QR, and when a payment is
        // later deleted (a deleted row is no longer Success).
        decimal handedBack = await dbContext.TicketPaymentDetails
            .Where(p => p.TicketId == ticketId
                        && p.Status == TicketPaymentStatus.Success
                        && p.Amount < 0m)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;

        ticket.PaidAmount = paid;
        ticket.RefundAmount = Math.Max(0m, paid - ticket.TotalAmount);
        ticket.ChangeAmount = -handedBack;   // rows are negative; store the amount handed back
        ticket.UpdatedAt = clock.UtcNow;
    }
}
