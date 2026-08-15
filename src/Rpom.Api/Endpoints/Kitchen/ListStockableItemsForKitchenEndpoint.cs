using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Items.ListItems;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Kitchen;

/// <summary>
/// Operational read-only endpoint: Kitchen xem danh sách item stockable (nguyên liệu)
/// cho IngredientLockBoard. Không cần master_data:view.
/// Luôn filter isActive=true + isStockable=true.
/// </summary>
internal sealed class ListStockableItemsForKitchenEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/items/stockable",
                async (string? search, int? pageNumber, int? pageSize, ISender sender, CancellationToken ct) =>
                {
                    var pg = pageNumber ?? 1;
                    var ps = pageSize ?? 100;

                    // Luôn filter isActive=true cho kitchen
                    Result<Page<ListItems.Item>> result = await sender.Send(new ListItems.Query(
                        CategoryId: null,
                        Search: search,
                        IsActive: true,
                        PageNumber: pg,
                        PageSize: ps), ct);

                    // Filter chỉ lấy stockable items
                    if (result.IsSuccess && result.Value?.Items != null)
                    {
                        var stockableOnly = result.Value.Items.Where(i => i.IsStockable).ToList();
                        var filtered = new Page<ListItems.Item>(stockableOnly, stockableOnly.Count, pg, ps);
                        return Result.Success(filtered).MatchOk();
                    }

                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.KdsView)
            .WithTags("Kitchen")
            .WithName("ListStockableItemsForKitchen")
            .Produces<ApiResult<Page<ListItems.Item>>>()
            .WithSummary("List active stockable items for kitchen — operational read-only, no master_data:view needed.");
    }
}
