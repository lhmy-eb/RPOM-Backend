using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.LockItemArea;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class LockItemAreaEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/kitchen/items/{itemId:int}/lock",
                async (int itemId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new LockItemArea.Command(
                            itemId, request.AreaIds, request.AllServingAreas,
                            request.LockContainingSetMenus, request.Note), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ItemToggleAvailability)
            .Produces<ApiResult<LockItemArea.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("Kitchen")
            .WithName("LockItemArea")
            .WithSummary("Kitchen marks an item out-of-stock by area; optionally cascades to containing set menus. Notifies the relevant counters.");
    }

    internal sealed record Request(
        bool AllServingAreas,
        IReadOnlyList<int>? AreaIds,
        bool LockContainingSetMenus,
        string? Note);
}
