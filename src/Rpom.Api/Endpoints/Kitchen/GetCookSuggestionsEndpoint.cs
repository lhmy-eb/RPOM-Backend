using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.CookSuggestions;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class GetCookSuggestionsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/cook-suggestions",
                async (ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetCookSuggestions.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.KdsView)
            .Produces<ApiResult<GetCookSuggestions.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithTags("Kitchen")
            .WithName("GetCookSuggestions")
            .WithSummary("KDS: Advisory \"cook next\" list for the current kitchen station, ranked by ATC scheduling rule.");
    }
}
