using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Lookups.GetDocumentTypes;

public static class GetDocumentTypes
{
    public sealed record Query(string? Direction) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(int Id, string Code, string Name, string Direction);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query q, CancellationToken ct)
        {
            IReadOnlyList<Response> rows = await db.DocumentTypes
                .Where(t => t.IsActive && (q.Direction == null || t.Direction == q.Direction))
                .OrderBy(t => t.Direction).ThenBy(t => t.Name)
                .Select(t => new Response(t.Id, t.Code, t.Name, t.Direction))
                .ToListAsync(ct);
            return Result.Success(rows);
        }
    }
}
