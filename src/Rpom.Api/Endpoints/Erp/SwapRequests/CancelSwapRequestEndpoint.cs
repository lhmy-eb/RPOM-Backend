using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.SwapRequests.CancelSwapRequest;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.SwapRequests;

internal sealed class CancelSwapRequestEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/swap-requests/{id:int}/cancel",
                async (int id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new CancelSwapRequest.Command(id), ct);
                    return result.MatchNoContent();
                })
            .RequireAuthorization(Permissions.SwapRequest)
            .WithTags("SwapRequests")
            .WithName("CancelSwapRequest")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Requester withdraws their own still-pending swap request.");
    }
}
