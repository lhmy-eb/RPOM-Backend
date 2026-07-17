using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;

namespace Rpom.Application.CashDocuments.GetCashDocument;

/// <summary>Get a single cash voucher (phiếu thu/chi) by Document id. Read-only.</summary>
public static class GetCashDocument
{
    public sealed record Query(long DocumentId) : IQuery<Response>;

    public sealed record Response(
        long DocumentId,
        string Code,
        string Direction,
        int DocumentTypeId,
        string DocumentTypeName,
        decimal Amount,
        string? PartyName,
        string? Description,
        long CashDrawerSessionId,
        int CounterId,
        string Status,
        DateTime CreatedAt);

    private sealed record Detail(decimal Amount, string? Party, long CashDrawerSessionId, int CounterId);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query q, CancellationToken ct)
        {
            Document? doc = await db.Documents
                .Include(d => d.DocumentType)
                .FirstOrDefaultAsync(d => d.Id == q.DocumentId, ct);
            if (doc is null)
            {
                return Result.Failure<Response>(CashDocumentErrors.NotFound);
            }

            Detail? detail = doc.Direction == DocumentDirection.Receive
                ? await db.Receives.Where(r => r.DocumentId == doc.Id)
                    .Select(r => new Detail(r.Amount, r.PayerName, r.CashDrawerSessionId, r.CounterId))
                    .FirstOrDefaultAsync(ct)
                : await db.Payments.Where(p => p.DocumentId == doc.Id)
                    .Select(p => new Detail(p.Amount, p.PayeeName, p.CashDrawerSessionId, p.CounterId))
                    .FirstOrDefaultAsync(ct);
            if (detail is null)
            {
                return Result.Failure<Response>(CashDocumentErrors.NotFound);
            }

            return Result.Success(new Response(
                doc.Id, doc.Code, doc.Direction, doc.DocumentTypeId, doc.DocumentType.Name,
                detail.Amount, detail.Party, doc.Description, detail.CashDrawerSessionId, detail.CounterId,
                doc.Status, doc.CreatedAt));
        }
    }
}
