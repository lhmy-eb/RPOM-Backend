using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.SwapRequests.ListSwapRequests;

namespace Rpom.Api.Endpoints.Erp.SwapRequests;

internal sealed class ListSwapRequestsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/swap-requests",
                async ([FromQuery] string? status, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ListSwapRequests.Query(status, Mine: false), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.SwapApprove)
            .WithTags("SwapRequests")
            .WithName("ListSwapRequests")
            .Produces<ApiResult<IReadOnlyList<ListSwapRequests.Response>>>(StatusCodes.Status200OK)
            .WithSummary("Manager: all swap requests, optionally filtered by ?status=PENDING|APPROVED|...");
    }
}
