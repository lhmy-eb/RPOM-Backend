using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.SwapRequests.RejectSwapRequest;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.SwapRequests;

internal sealed class RejectSwapRequestEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/swap-requests/{id:int}/reject",
                async (int id, [FromBody] Request? request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new RejectSwapRequest.Command(id, request?.Note), ct);
                    return result.MatchNoContent();
                })
            .RequireAuthorization(Permissions.SwapApprove)
            .WithTags("SwapRequests")
            .WithName("RejectSwapRequest")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Manager rejects a pending swap request with an optional reason. Body { note?:string }.");
    }

    internal sealed record Request(string? Note);
}
