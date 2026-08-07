using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Kitchen.GetIngredientLocks;

/// <summary>
///     Danh sách NGUYÊN LIỆU (material) toàn hệ thống cho màn quản lý khoá "hết hàng" nguyên liệu — global,
///     KHÔNG theo Area/Station. Nguyên liệu = item được dùng làm material trong ít nhất 1 BomLine active.
///     Mỗi dòng kèm trạng thái khoá (<c>IsLocked</c> từ IngredientLock) + danh sách món HasRecipe sẽ bị
///     khoá lây khi khoá nguyên liệu này. Permission <c>item:toggle_availability</c>.
/// </summary>
public static class GetIngredientLocks
{
    public sealed record Query(string? Search) : IQuery<Response>;

    public sealed record Response(IReadOnlyList<Ingredient> Ingredients);

    public sealed record Ingredient(
        int ItemId,
        string Code,
        string Name,
        string? ImageUrl,
        string BaseUomCode,
        decimal CurrentQty,
        decimal? LowStockThreshold,
        bool IsLocked,
        string? LockNote,
        DateTime? LockedAt,
        IReadOnlyList<AffectedItem> AffectedItems);

    public sealed record AffectedItem(int ItemId, string Code, string Name);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            // Nguyên liệu = MaterialItemId trong BomLine active.
            var materialIds = await db.BomLines
                .Where(bl => bl.IsActive)
                .Select(bl => bl.MaterialItemId)
                .Distinct()
                .ToListAsync(ct);
            if (materialIds.Count == 0)
                return Result.Success(new Response([]));

            var q = db.Items.AsNoTracking().Where(i => materialIds.Contains(i.Id));
            if (!string.IsNullOrWhiteSpace(request.Search))
            {
                var s = request.Search.Trim().ToLower();
                q = q.Where(i => i.Code.ToLower().Contains(s) || i.Name.ToLower().Contains(s));
            }

            var items = await q
                .OrderBy(i => i.Name)
                .Select(i => new
                {
                    i.Id,
                    i.Code,
                    i.Name,
                    i.ImageUrl,
                    BaseUomCode = i.BaseUom.Code,
                    i.LowStockThreshold,
                    CurrentQty = db.ItemStocks
                        .Where(st => st.ItemId == i.Id)
                        .Select(st => (decimal?)st.CurrentQty)
                        .FirstOrDefault() ?? 0m
                })
                .ToListAsync(ct);

            var itemIds = items.Select(i => i.Id).ToList();

            var locks = (await db.IngredientLocks
                    .Where(l => itemIds.Contains(l.ItemId))
                    .Select(l => new { l.ItemId, l.Note, l.LockedAt })
                    .ToListAsync(ct))
                .ToDictionary(l => l.ItemId);

            // Món HasRecipe dùng từng material (qua BOM active) → affected items.
            var affectedByMaterial = (await db.BomLines
                    .Where(bl => bl.IsActive && itemIds.Contains(bl.MaterialItemId))
                    .Select(bl => new
                    {
                        bl.MaterialItemId,
                        SellableId = bl.SellableItemId,
                        bl.SellableItem.Code,
                        bl.SellableItem.Name
                    })
                    .Distinct()
                    .ToListAsync(ct))
                .GroupBy(x => x.MaterialItemId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(x => new AffectedItem(x.SellableId, x.Code, x.Name)).ToList());

            var rows = items.Select(i =>
            {
                locks.TryGetValue(i.Id, out var lk);
                return new Ingredient(
                    i.Id, i.Code, i.Name, i.ImageUrl, i.BaseUomCode, i.CurrentQty, i.LowStockThreshold,
                    lk is not null, lk?.Note, lk?.LockedAt,
                    affectedByMaterial.GetValueOrDefault(i.Id) ?? []);
            }).ToList();

            return Result.Success(new Response(rows));
        }
    }
}
