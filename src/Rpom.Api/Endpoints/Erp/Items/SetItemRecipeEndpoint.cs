using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Items.SetItemRecipe;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Items;

internal sealed class SetItemRecipeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/items/{itemId:int}/recipe-flag",
                async (int itemId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<SetItemRecipe.Response> result =
                        await sender.Send(new SetItemRecipe.Command(itemId, request.HasRecipe), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.MasterDataManage)
            .WithTags("Items")
            .WithName("SetItemRecipe")
            .Produces<ApiResult<SetItemRecipe.Response>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Turn an item's recipe (BOM) flag on or off.")
            .WithDescription(
                "Request: route itemId (int); JSON body { hasRecipe:bool }. "
                + "409 when the item is used as a material elsewhere, is stock-tracked, "
                + "or still has BOM lines while being turned off.");
    }

    internal sealed record Request(bool HasRecipe);
}
