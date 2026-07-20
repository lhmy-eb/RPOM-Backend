using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.SwapRequests.ApproveSwapRequest;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.SwapRequests;

internal sealed class ApproveSwapRequestEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/swap-requests/{id:int}/approve",
                async (int id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ApproveSwapRequest.Command(id), ct);
                    return result.MatchNoContent();
                })
            .RequireAuthorization(Permissions.SwapApprove)
            .WithTags("SwapRequests")
            .WithName("ApproveSwapRequest")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Manager approves: the two assignments exchange staff. 409 Swap.AssignmentChanged if "
                + "either assignment was edited since the request was created.");
    }
}
