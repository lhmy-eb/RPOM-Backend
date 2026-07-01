using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Printing.ListPrintTemplates;

public static class ListPrintTemplates
{
    public sealed record Query() : IQuery<Response>;
    public sealed record Response(IReadOnlyList<Item> Templates);
    public sealed record Item(int Id, string PrintType, string Name, int Version, DateTime UpdatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var items = await db.PrintTemplates.AsNoTracking()
                .OrderBy(t => t.PrintType)
                .Select(t => new Item(t.Id, t.PrintType, t.Name, t.Version, t.UpdatedAt))
                .ToListAsync(ct);

            return Result.Success(new Response(items));
        }
    }
}
