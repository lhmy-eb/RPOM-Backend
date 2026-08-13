using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;

namespace Rpom.Application.Items.ListRecipeItems;

/// <summary>
///     Items for the recipe window, split by <c>HasRecipe</c>.
///     <para>
///         <c>HasRecipe = true</c> lists dishes that already have a recipe, each with its BOM line
///         counts so the window can flag a dish that has the flag on but nothing to deduct.
///     </para>
///     <para>
///         <c>HasRecipe = false</c> lists only items that could actually be turned into a recipe:
///         stock-tracked items and items already used as someone's material are filtered out,
///         because <see cref="ItemRecipeRules" /> would reject them anyway. Offering them and then
///         failing the write would be the window's only source of dead ends.
///     </para>
/// </summary>
public static class ListRecipeItems
{
    public sealed record Query(
        bool HasRecipe,
        int? CategoryId,
        string? Search,
        bool? IsActive,
        int PageNumber,
        int PageSize) : IQuery<Page<Item>>;

    public sealed record Item(
        int Id,
        string Code,
        string Name,
        string BaseUomCode,
        string BaseUomName,
        bool HasRecipe,
        bool IsActive,
        int BomLineCount,
        int ActiveBomLineCount,
        int? KitchenStationId,
        string? KitchenStationName,
        int? PrimaryCategoryId,
        string? PrimaryCategoryName);

    internal sealed class Validator : AbstractValidator<Query>
    {
        public Validator(IConfigValueService config)
        {
            RuleFor(x => x.PageNumber).GreaterThanOrEqualTo(1);
            RuleFor(x => x.PageSize).GreaterThanOrEqualTo(1);
            RuleFor(x => x.PageSize)
                .MustAsync(async (size, ct) =>
                    size <= await config.GetIntAsync(ConfigCodes.PaginationMaxPageSize, 500, ct))
                .WithMessage("PageSize vượt quá giới hạn tối đa cho phép.");
        }
    }

    internal sealed class Handler(IDbContext dbContext) : IQueryHandler<Query, Page<Item>>
    {
        public async Task<Result<Page<Item>>> Handle(Query request, CancellationToken ct)
        {
            IQueryable<Domain.Menu.Item> q = dbContext.Items
                .Where(x => x.HasRecipe == request.HasRecipe);

            if (!request.HasRecipe)
            {
                // Eligibility mirror of ItemRecipeRules.ValidateTransitionAsync(newHasRecipe: true).
                q = q.Where(x => !x.IsStockable)
                    .Where(x => !dbContext.BomLines.Any(bl => bl.MaterialItemId == x.Id));
            }

            if (request.IsActive.HasValue)
            {
                q = q.Where(x => x.IsActive == request.IsActive.Value);
            }

            if (!string.IsNullOrWhiteSpace(request.Search))
            {
                string s = request.Search.Trim().ToLower();
                q = q.Where(x => x.Code.ToLower().Contains(s) || x.Name.ToLower().Contains(s));
            }

            if (request.CategoryId.HasValue)
            {
                var root = await dbContext.Categories
                    .Where(c => c.Id == request.CategoryId.Value)
                    .Select(c => new { c.Id, c.Path })
                    .FirstOrDefaultAsync(ct);

                if (root is null)
                {
                    return Result.Success(
                        new Page<Item>(Array.Empty<Item>(), 0, request.PageNumber, request.PageSize));
                }

                List<int> idsInSubtree = await dbContext.Categories
                    .Where(c => c.Id == root.Id || EF.Functions.Like(c.Path, root.Path + "%"))
                    .Select(c => c.Id)
                    .ToListAsync(ct);

                q = q.Where(x => x.ItemCategories.Any(ic => idsInSubtree.Contains(ic.CategoryId)));
            }

            int totalCount = await q.CountAsync(ct);

            List<Item> items = await q
                .OrderBy(x => x.Name)
                .Skip((request.PageNumber - 1) * request.PageSize)
                .Take(request.PageSize)
                .Select(x => new Item(
                    x.Id,
                    x.Code,
                    x.Name,
                    x.BaseUom.Code,
                    x.BaseUom.Name,
                    x.HasRecipe,
                    x.IsActive,
                    dbContext.BomLines.Count(bl => bl.SellableItemId == x.Id),
                    dbContext.BomLines.Count(bl => bl.SellableItemId == x.Id && bl.IsActive),
                    x.KitchenStationId,
                    x.KitchenStation != null ? x.KitchenStation.Name : null,
                    x.ItemCategories.Where(ic => ic.IsMain).Select(ic => (int?)ic.CategoryId).FirstOrDefault(),
                    x.ItemCategories.Where(ic => ic.IsMain).Select(ic => ic.Category.Name).FirstOrDefault()))
                .ToListAsync(ct);

            return Result.Success(new Page<Item>(items, totalCount, request.PageNumber, request.PageSize));
        }
    }
}
