using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.LockSuggestions.ApproveLockSuggestion;

namespace Rpom.Api.Endpoints.Kitchen.LockSuggestions;

internal sealed class ApproveLockSuggestionEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/kitchen/lock-suggestions/{id:long}/approve",
                async (long id, [FromBody] Request? request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new ApproveLockSuggestion.Command(id, request?.ItemIds), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiLockSuggestionReview)
            .Produces<ApiResult<ApproveLockSuggestion.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("LockSuggestions")
            .WithName("ApproveLockSuggestion")
            .WithSummary("Approve a lock-suggestion (all LLM-recommended lines, or a subset via itemIds); locks via LockItemArea.");
    }

    internal sealed record Request(int[]? ItemIds);
}
