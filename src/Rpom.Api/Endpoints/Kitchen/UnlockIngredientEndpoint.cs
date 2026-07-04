using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.UnlockIngredient;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class UnlockIngredientEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/kitchen/ingredients/{itemId:int}/unlock",
                async (int itemId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new UnlockIngredient.Command(itemId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ItemToggleAvailability)
            .Produces<ApiResult<UnlockIngredient.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithTags("Kitchen")
            .WithName("UnlockIngredient")
            .WithSummary("Globally unlock an ingredient; frees recipe items no longer blocked by any locked ingredient.");
    }
}
