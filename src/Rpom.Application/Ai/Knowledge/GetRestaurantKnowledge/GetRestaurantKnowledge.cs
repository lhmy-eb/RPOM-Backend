using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.Knowledge.GetRestaurantKnowledge;

public static class GetRestaurantKnowledge
{
    public sealed record Query(long Id) : IQuery<Response>;

    public sealed record Response(long Id, string Title, string Content, bool IsActive, DateTime UpdatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            Response? row = await db.RestaurantKnowledge
                .Where(x => x.Id == request.Id)
                .Select(x => new Response(x.Id, x.Title, x.Content, x.IsActive, x.UpdatedAt))
                .FirstOrDefaultAsync(ct);

            return row is null
                ? Result.Failure<Response>(RestaurantKnowledgeErrors.NotFound)
                : Result.Success(row);
        }
    }
}
