using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.LockSuggestions.GetPendingLockSuggestions;

namespace Rpom.Api.Endpoints.Kitchen.LockSuggestions;

internal sealed class GetPendingLockSuggestionsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/lock-suggestions/pending",
                async (ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetPendingLockSuggestions.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiLockSuggestionView)
            .Produces<ApiResult<GetPendingLockSuggestions.Response>>(StatusCodes.Status200OK)
            .WithTags("LockSuggestions")
            .WithName("GetPendingLockSuggestions")
            .WithSummary("List READY (not yet expired) AI lock-suggestions awaiting KDS review.");
    }
}
