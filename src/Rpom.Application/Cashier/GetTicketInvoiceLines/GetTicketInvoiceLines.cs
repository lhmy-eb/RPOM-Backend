using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Billing.DocumentProjection;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.GetTicketInvoiceLines;

public static class GetTicketInvoiceLines
{
    public sealed record Query(long TicketId) : IQuery<Response>;

    public sealed record Response(IReadOnlyList<Line> Lines);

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

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            TicketInvoice? snap = await db.TicketInvoices
                .FirstOrDefaultAsync(t => t.TicketId == request.TicketId, ct);
            if (snap is null) return Result.Failure<Response>(TicketInvoiceErrors.NotFound);

            List<TicketInvoiceLine> sourceLines = await db.TicketInvoiceLines
                .Where(l => l.TicketInvoiceId == snap.Id)
                .OrderBy(l => l.DisplayOrder)
                .ToListAsync(ct);

            Result<BillingDocument> projected = BillingDocumentProjector.Project(
                BillingDocumentSourceFactory.FromInvoice(snap, sourceLines));
            if (projected.IsFailure) return Result.Failure<Response>(projected.Error);

            List<Line> lines = projected.Value.Lines.Select(line => new Line(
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

            return Result.Success(new Response(lines));
        }
    }
}
