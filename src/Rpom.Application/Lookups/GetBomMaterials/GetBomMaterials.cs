using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;

namespace Rpom.Application.Lookups.GetBomMaterials;

/// <summary>
///     Items valid as a BOM material (recipe ingredient): stockable, without a recipe of
///     their own, and filed under the NGUYEN_VAT_LIEU root. Mirrors CreateBomLine's guards
///     so the picker never offers a choice the write would reject. Each row carries the base
///     UoM for the BOM quantity unit selector.
/// </summary>
public static class GetBomMaterials
{
    public sealed record Query(string? Search) : IQuery<IReadOnlyList<MaterialItem>>;

    public sealed record MaterialItem(
        int ItemId,
        string Code,
        string Name,
        int BaseUomId,
        string BaseUomCode,
        string BaseUomName);

    internal sealed class Handler(IDbContext dbContext)
        : IQueryHandler<Query, IReadOnlyList<MaterialItem>>
    {
        public async Task<Result<IReadOnlyList<MaterialItem>>> Handle(Query request, CancellationToken ct)
        {
            // Being stockable is not enough to be an ingredient: a canned drink is
            // stocked and has no recipe, yet it is sold, not cooked with. What makes
            // an item a raw material is descending from the NGUYEN_VAT_LIEU root —
            // the same signal CreateItem uses to decide an item is not sellable.
            string? rawRootPath = await dbContext.Categories
                .Where(c => c.Code == CategoryCodes.NguyenVatLieu)
                .Select(c => c.Path)
                .FirstOrDefaultAsync(ct);

            if (rawRootPath is null)
            {
                return Result.Success<IReadOnlyList<MaterialItem>>(Array.Empty<MaterialItem>());
            }

            var q = dbContext.Items
                .Where(i => i.IsStockable && !i.HasRecipe && i.IsActive)
                .Where(i => i.ItemCategories.Any(ic =>
                    ic.IsMain && ic.Category.Path.StartsWith(rawRootPath)));

            if (!string.IsNullOrWhiteSpace(request.Search))
            {
                string s = request.Search.Trim().ToLower();
                q = q.Where(i => i.Code.ToLower().Contains(s) || i.Name.ToLower().Contains(s));
            }

            List<MaterialItem> rows = await q
                .OrderBy(i => i.Name)
                .Select(i => new MaterialItem(
                    i.Id, i.Code, i.Name, i.BaseUomId, i.BaseUom.Code, i.BaseUom.Name))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<MaterialItem>>(rows);
        }
    }
}
