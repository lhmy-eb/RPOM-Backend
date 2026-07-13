using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.UnlockItemArea;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class UnlockItemAreaEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/kitchen/items/{itemId:int}/unlock",
                async (int itemId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new UnlockItemArea.Command(
                            itemId, request.AreaIds, request.AllServingAreas, request.Note), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ItemToggleAvailability)
            .Produces<ApiResult<UnlockItemArea.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("Kitchen")
            .WithName("UnlockItemArea")
            .WithSummary("Kitchen marks an item back-in-stock by area (unlock). Notifies the relevant counters. "
                + "Set menu: exactly ONE area per call (no allServingAreas) — 200 if unlocked, 409 if still blocked. "
                + "Regular items: allServingAreas or multiple areas allowed.");
    }

    internal sealed record Request(
        bool AllServingAreas,
        IReadOnlyList<int>? AreaIds,
        string? Note);
}
