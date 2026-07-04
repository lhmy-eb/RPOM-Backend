using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.GetIngredientLocks;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class GetIngredientLocksEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/ingredient-locks",
                async ([FromQuery] string? search, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetIngredientLocks.Query(search), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ItemToggleAvailability)
            .Produces<ApiResult<GetIngredientLocks.Response>>(StatusCodes.Status200OK)
            .WithTags("Kitchen")
            .WithName("GetIngredientLocks")
            .WithSummary("List ingredients (materials via BOM) with global lock state + the recipe items each one blocks.");
    }
}
