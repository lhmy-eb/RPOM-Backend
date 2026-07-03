using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.GetReturnIngredients;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class GetReturnIngredientsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/order-items/{orderItemId:long}/return-ingredients",
                async (long orderItemId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetReturnIngredients.Query(orderItemId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.OrderItemProcessReturn)
            .Produces<ApiResult<GetReturnIngredients.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("Kitchen")
            .WithName("GetReturnIngredients")
            .WithSummary("Ingredient list to fill in when processing a return");
    }
}
