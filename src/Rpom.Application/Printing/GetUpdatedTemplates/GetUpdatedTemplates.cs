using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Printing.GetUpdatedTemplates;

public static class GetUpdatedTemplates
{
    public sealed record Query(int SinceVersion) : IQuery<Response>;
    public sealed record Response(IReadOnlyList<Template> Templates);
    public sealed record Template(string PrintType, string Name, int Version, string FileContentBase64);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var rows = await db.PrintTemplates.AsNoTracking()
                .Where(t => t.Version > request.SinceVersion)
                .Select(t => new { t.PrintType, t.Name, t.Version, t.FileContent })
                .ToListAsync(ct);

            var templates = rows
                .Select(t => new Template(t.PrintType, t.Name, t.Version, Convert.ToBase64String(t.FileContent)))
                .ToList();

            return Result.Success(new Response(templates));
        }
    }
}
