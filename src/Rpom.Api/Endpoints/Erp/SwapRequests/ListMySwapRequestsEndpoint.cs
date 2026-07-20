using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.SwapRequests.ListSwapRequests;

namespace Rpom.Api.Endpoints.Erp.SwapRequests;

internal sealed class ListMySwapRequestsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/swap-requests/mine",
                async ([FromQuery] string? status, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ListSwapRequests.Query(status, Mine: true), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.SwapRequest)
            .WithTags("SwapRequests")
            .WithName("ListMySwapRequests")
            .Produces<ApiResult<IReadOnlyList<ListSwapRequests.Response>>>(StatusCodes.Status200OK)
            .WithSummary("Staff: own swap requests (as requester or target), optionally filtered by ?status=");
    }
}
