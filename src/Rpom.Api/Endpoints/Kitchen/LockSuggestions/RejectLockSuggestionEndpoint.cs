using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.LockSuggestions.RejectLockSuggestion;

namespace Rpom.Api.Endpoints.Kitchen.LockSuggestions;

internal sealed class RejectLockSuggestionEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/kitchen/lock-suggestions/{id:long}/reject",
                async (long id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new RejectLockSuggestion.Command(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiLockSuggestionReview)
            .Produces<ApiResult<RejectLockSuggestion.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("LockSuggestions")
            .WithName("RejectLockSuggestion")
            .WithSummary("Reject a lock-suggestion outright — no lock action taken.");
    }
}
