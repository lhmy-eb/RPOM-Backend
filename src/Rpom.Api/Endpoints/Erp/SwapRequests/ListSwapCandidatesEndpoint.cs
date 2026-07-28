using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.SwapRequests.ListSwapCandidates;

namespace Rpom.Api.Endpoints.Erp.SwapRequests;

internal sealed class ListSwapCandidatesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/swap-requests/candidates",
                async ([FromQuery] int requesterAssignmentId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ListSwapCandidates.Query(requesterAssignmentId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.SwapRequest)
            .WithTags("SwapRequests")
            .WithName("ListSwapCandidates")
            .Produces<ApiResult<IReadOnlyList<ListSwapCandidates.Response>>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Staff: assignments (with staff name) that the given own assignment "
                + "(?requesterAssignmentId=) can be swapped with — same role, another staff, published, "
                + "within lead-time, not already pending.");
    }
}
