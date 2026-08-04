using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.Knowledge.ListRestaurantKnowledge;

public static class ListRestaurantKnowledge
{
    public sealed record Query() : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(long Id, string Title, bool IsActive, DateTime UpdatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query request, CancellationToken ct)
        {
            List<Response> rows = await db.RestaurantKnowledge
                .OrderByDescending(x => x.UpdatedAt)
                .Select(x => new Response(x.Id, x.Title, x.IsActive, x.UpdatedAt))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<Response>>(rows);
        }
    }
}
