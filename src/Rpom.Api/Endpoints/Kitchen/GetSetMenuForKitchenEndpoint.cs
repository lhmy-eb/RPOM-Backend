using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.SetMenus.GetSetMenu;

namespace Rpom.Api.Endpoints.Kitchen;

/// <summary>
/// Operational read-only endpoint: Kitchen xem cấu trúc set menu
/// để xử lý return/lock theo component. Không cần master_data:view.
/// </summary>
internal sealed class GetSetMenuForKitchenEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/items/{itemId:int}/set-menu",
                async (int itemId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetSetMenu.Query(itemId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.KdsView)
            .WithTags("Kitchen")
            .WithName("GetSetMenuForKitchen")
            .Produces<ApiResult<GetSetMenu.Response>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Get set-menu spec for kitchen — operational read-only, no master_data:view needed.");
    }
}
