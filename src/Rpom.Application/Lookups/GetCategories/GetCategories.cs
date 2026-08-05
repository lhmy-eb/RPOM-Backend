using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Lookups.GetCategories;

public static class GetCategories
{
    public sealed record Query : IQuery<IReadOnlyList<CategoryItem>>;

    public sealed record CategoryItem(int Id, string Name, int? ParentId, short DisplayOrder);

    internal sealed class Handler(IDbContext dbContext) : IQueryHandler<Query, IReadOnlyList<CategoryItem>>
    {
        public async Task<Result<IReadOnlyList<CategoryItem>>> Handle(Query request, CancellationToken ct)
        {
            List<CategoryItem> rows = await dbContext.Categories
                .Where(x => x.IsActive)
                .OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name)
                .Select(x => new CategoryItem(x.Id, x.Name, x.ParentId, x.DisplayOrder))
                .ToListAsync(ct);
            return Result.Success<IReadOnlyList<CategoryItem>>(rows);
        }
    }
}
