using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.SwapRequests.CreateSwapRequest;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.SwapRequests;

internal sealed class CreateSwapRequestEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/swap-requests",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<CreateSwapRequest.Response> result = await sender.Send(
                        new CreateSwapRequest.Command(request.RequesterAssignmentId, request.TargetAssignmentId, request.Reason), ct);
                    return result.MatchCreated(u => $"/api/swap-requests/{u.Id}");
                })
            .RequireAuthorization(Permissions.SwapRequest)
            .WithTags("SwapRequests")
            .WithName("CreateSwapRequest")
            .Produces<ApiResult<CreateSwapRequest.Response>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Staff requests a swap with a same-role colleague's shift on a published schedule. "
                + "Must be created at least schedule.swap_request_lead_time_hours before the earlier shift.");
    }

    internal sealed record Request(int RequesterAssignmentId, int TargetAssignmentId, string? Reason);
}
