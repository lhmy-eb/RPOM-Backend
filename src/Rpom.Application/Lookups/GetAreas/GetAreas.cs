using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Lookups.GetAreas;

public static class GetAreas
{
    public sealed record Query : IQuery<IReadOnlyList<AreaItem>>;

    public sealed record AreaItem(int Id, string Name, int CounterId, short DisplayOrder);

    internal sealed class Handler(IDbContext dbContext) : IQueryHandler<Query, IReadOnlyList<AreaItem>>
    {
        public async Task<Result<IReadOnlyList<AreaItem>>> Handle(Query request, CancellationToken ct)
        {
            List<AreaItem> rows = await dbContext.Areas
                .Where(x => x.IsActive)
                .OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name)
                .Select(x => new AreaItem(x.Id, x.Name, x.CounterId, x.DisplayOrder))
                .ToListAsync(ct);
            return Result.Success<IReadOnlyList<AreaItem>>(rows);
        }
    }
}
