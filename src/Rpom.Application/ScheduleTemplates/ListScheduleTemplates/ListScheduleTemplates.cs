using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.ScheduleTemplates.ListScheduleTemplates;

public static class ListScheduleTemplates
{
    public sealed record Query : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(int Id, string Name, string? Description, bool IsActive, int LineCount);

    internal sealed class Handler(IDbContext dbContext) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query request, CancellationToken ct)
        {
            List<Response> rows = await dbContext.ScheduleTemplates
                .Where(x => x.IsActive)
                .OrderBy(x => x.Name)
                .Select(x => new Response(x.Id, x.Name, x.Description, x.IsActive, x.Lines.Count))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<Response>>(rows);
        }
    }
}
