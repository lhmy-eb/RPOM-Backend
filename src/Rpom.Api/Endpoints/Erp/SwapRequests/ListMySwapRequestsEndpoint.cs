using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.SwapRequests.ListMySwapRequests;

namespace Rpom.Api.Endpoints.Erp.SwapRequests;

internal sealed class ListMySwapRequestsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/swap-requests/mine",
                async ([FromQuery] string? status, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ListMySwapRequests.Query(status), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.SwapRequest)
            .WithTags("SwapRequests")
            .WithName("ListMySwapRequests")
            .Produces<ApiResult<ListMySwapRequests.Response>>(StatusCodes.Status200OK)
            .WithSummary("Staff: own swap requests split into two lists — Created (as requester) and "
                + "Incoming (as target). Optionally filtered by ?status=");
    }
}
