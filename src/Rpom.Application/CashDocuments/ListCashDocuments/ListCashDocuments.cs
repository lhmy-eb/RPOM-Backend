using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;

namespace Rpom.Application.CashDocuments.ListCashDocuments;

/// <summary>
///     List cash vouchers (phiếu thu/chi) with optional filters. Merges Receive + Payment detail
///     rows into one flat list, newest first. Read-only — no AuditLog entry.
/// </summary>
public static class ListCashDocuments
{
    public sealed record Query(
        long? CashDrawerSessionId,
        int? CounterId,
        string? Direction,
        DateOnly? FromDate,
        DateOnly? ToDate,
        string? Status) : IQuery<IReadOnlyList<Response>>;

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

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query q, CancellationToken ct)
        {
            IQueryable<Document> docs = db.Documents;
            if (q.Direction is not null)
            {
                docs = docs.Where(d => d.Direction == q.Direction);
            }

            if (q.Status is not null)
            {
                docs = docs.Where(d => d.Status == q.Status);
            }

            if (q.FromDate is not null)
            {
                docs = docs.Where(d => d.DocumentDate >= q.FromDate);
            }

            if (q.ToDate is not null)
            {
                docs = docs.Where(d => d.DocumentDate <= q.ToDate);
            }

            List<Response> receives = await docs
                .Where(d => d.Direction == DocumentDirection.Receive)
                .Join(db.Receives, d => d.Id, r => r.DocumentId, (d, r) => new Response(
                    d.Id, d.Code, d.Direction, d.DocumentTypeId, d.DocumentType.Name,
                    r.Amount, r.PayerName, d.Description, r.CashDrawerSessionId, r.CounterId,
                    d.Status, d.CreatedAt))
                .Where(x => (q.CashDrawerSessionId == null || x.CashDrawerSessionId == q.CashDrawerSessionId)
                            && (q.CounterId == null || x.CounterId == q.CounterId))
                .ToListAsync(ct);

            List<Response> payments = await docs
                .Where(d => d.Direction == DocumentDirection.Payment)
                .Join(db.Payments, d => d.Id, p => p.DocumentId, (d, p) => new Response(
                    d.Id, d.Code, d.Direction, d.DocumentTypeId, d.DocumentType.Name,
                    p.Amount, p.PayeeName, d.Description, p.CashDrawerSessionId, p.CounterId,
                    d.Status, d.CreatedAt))
                .Where(x => (q.CashDrawerSessionId == null || x.CashDrawerSessionId == q.CashDrawerSessionId)
                            && (q.CounterId == null || x.CounterId == q.CounterId))
                .ToListAsync(ct);

            IReadOnlyList<Response> merged = receives
                .Concat(payments)
                .OrderByDescending(x => x.CreatedAt)
                .ToList();
            return Result.Success(merged);
        }
    }
}
