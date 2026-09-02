using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Billing.DocumentProjection;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.GetEInvoiceDetail;

public static class GetEInvoiceDetail
{
    public sealed record Query(long TicketId) : IQuery<Response>;

    public sealed record Response(Header Header, IReadOnlyList<Line> Lines);

    public sealed record Header(
        long TicketId,
        string TicketCode,
        string TableCode,
        DateTime InvoiceDate,
        int? InvoiceNumber,
        string? InvoiceSeries,
        string CustomerName,
        string BuyerType,
        string? TaxCode,
        string? Address,
        string? Email,
        string? PhoneNumber,
        string? Cccd,
        string? Notes,
        decimal AmountWithoutVat,
        decimal VatAmount,
        decimal TotalAmount,
        string Status,
        string? Mcqt,
        string? LookupCode,
        DateTime? PublishedAt,
        string? LastError);

    public sealed record Line(
        string ItemCode,
        string ItemName,
        string UomName,
        decimal Quantity,
        decimal UnitPrice,
        decimal VatPercent,
        decimal AmountWithoutVat,
        decimal VatAmount,
        decimal TotalAmount,
        int DisplayOrder);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            EInvoice? e = await db.EInvoices
                .Include(x => x.Ticket)
                .FirstOrDefaultAsync(x => x.TicketId == request.TicketId, ct);

            // No request row yet (bill closed while einvoice.enabled was off): show what one WOULD
            // contain so the cashier can still review and issue. Nothing is written until they act.
            string ticketCode;
            if (e is null)
            {
                e = await ManualEInvoiceRequest.BuildDraftAsync(db, request.TicketId, clock.UtcNow, ct);
                if (e is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);

                // Read the code on its own instead of assigning e.Ticket: Ticket.EInvoice is an
                // inverse navigation, so pointing a detached draft at a tracked Ticket makes EF
                // fix up the graph and start tracking the draft as Added.
                ticketCode = await db.Tickets.AsNoTracking()
                    .Where(t => t.Id == request.TicketId)
                    .Select(t => t.Code)
                    .FirstAsync(ct);
            }
            else
            {
                ticketCode = e.Ticket.Code;
            }

            TicketInvoice? snap = await db.TicketInvoices
                .FirstOrDefaultAsync(t => t.TicketId == request.TicketId, ct);

            List<Line> lines = [];
            BillingDocument? document = null;
            if (snap is not null)
            {
                List<TicketInvoiceLine> sourceLines = await db.TicketInvoiceLines
                    .Where(l => l.TicketInvoiceId == snap.Id)
                    .OrderBy(l => l.DisplayOrder)
                    .ToListAsync(ct);

                Result<BillingDocument> projected = BillingDocumentProjector.Project(
                    BillingDocumentSourceFactory.FromInvoice(snap, sourceLines));
                if (projected.IsFailure) return Result.Failure<Response>(projected.Error);

                document = projected.Value;
                lines = document.Lines.Select(line => new Line(
                    line.ItemCode,
                    line.ItemName,
                    line.UomName,
                    line.Quantity,
                    line.UnitPrice,
                    line.VatPercent,
                    line.AmountWithoutVat,
                    line.VatAmount,
                    line.TotalAmount,
                    line.DisplayOrder)).ToList();
            }

            var header = new Header(
                TicketId: e.TicketId,
                TicketCode: ticketCode,
                TableCode: snap?.TableCode ?? string.Empty,
                InvoiceDate: e.PublishedAt ?? e.CreatedAt,
                InvoiceNumber: e.InvoiceNumber,
                InvoiceSeries: e.InvoiceSeries,
                CustomerName: e.CustomerName,
                BuyerType: e.BuyerType,
                TaxCode: e.TaxCode,
                Address: e.Address,
                Email: e.Email,
                PhoneNumber: e.PhoneNumber,
                Cccd: e.Cccd,
                Notes: e.Notes,
                AmountWithoutVat: document?.AmountWithoutVat ?? 0m,
                VatAmount: document?.VatAmount ?? 0m,
                TotalAmount: document?.TotalAmount ?? 0m,
                Status: e.Status,
                Mcqt: e.Mcqt,
                LookupCode: e.LookupCode,
                PublishedAt: e.PublishedAt,
                LastError: e.LastError);

            return Result.Success(new Response(header, lines));
        }
    }
}
