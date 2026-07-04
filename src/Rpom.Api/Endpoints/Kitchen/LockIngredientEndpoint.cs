using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.LockIngredient;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class LockIngredientEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/kitchen/ingredients/{itemId:int}/lock",
                async (int itemId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new LockIngredient.Command(itemId, request.Note), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ItemToggleAvailability)
            .Produces<ApiResult<LockIngredient.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithTags("Kitchen")
            .WithName("LockIngredient")
            .WithSummary("Globally lock an ingredient (material); cascades a lock to all recipe items using it.");
    }

    internal sealed record Request(string? Note);
}
