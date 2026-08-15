using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Items.GetItem;

namespace Rpom.Api.Endpoints.Kitchen;

/// <summary>
/// Operational read-only endpoint: Kitchen xem chi tiết item (tên, mô tả, kitchen station)
/// để hiển thị trên KDS và xử lý return/lock. Không cần master_data:view.
/// </summary>
internal sealed class GetItemForKitchenEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/items/{id:int}",
                async (int id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetItem.Query(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.KdsView)
            .WithTags("Kitchen")
            .WithName("GetItemForKitchen")
            .Produces<ApiResult<GetItem.Response>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Get item detail for kitchen — operational read-only, no master_data:view needed.");
    }
}
