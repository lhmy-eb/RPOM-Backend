using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.GetEInvoiceStatus;

public static class GetEInvoiceStatus
{
    public sealed record Query(long TicketId) : IQuery<Response>;

    public sealed record Response(
        long TicketId,
        string Status,
        string BuyerType,
        string CustomerName,
        string? TaxCode,
        string? Mcqt,
        string? LookupCode,
        int? InvoiceNumber,
        string? InvoiceSeries,
        DateTime? ScheduledPublishAt,
        DateTime? PublishedAt,
        int RetryCount,
        string? LastError);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            Response? response = await db.EInvoices
                .Where(e => e.TicketId == request.TicketId)
                .Select(e => new Response(
                    e.TicketId,
                    e.Status,
                    e.BuyerType,
                    e.CustomerName,
                    e.TaxCode,
                    e.Mcqt,
                    e.LookupCode,
                    e.InvoiceNumber,
                    e.InvoiceSeries,
                    e.ScheduledPublishAt,
                    e.PublishedAt,
                    e.RetryCount,
                    e.LastError))
                .FirstOrDefaultAsync(ct);

            if (response is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);

            return Result.Success(response);
        }
    }
}
