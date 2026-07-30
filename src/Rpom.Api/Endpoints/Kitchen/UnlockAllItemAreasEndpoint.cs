using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.UnlockAllItemAreas;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class UnlockAllItemAreasEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/kitchen/items/unlock-all",
                async ([FromBody] Request? request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new UnlockAllItemAreas.Command(request?.Note), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ItemToggleAvailability)
            .Produces<ApiResult<UnlockAllItemAreas.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithTags("Kitchen")
            .WithName("UnlockAllItemAreas")
            .WithSummary("Kitchen bulk-unlocks every F5 out-of-stock item of the current station across ALL areas. "
                + "Items still blocked by a locked ingredient are skipped (returned in `skipped`). "
                + "Does NOT notify Cashier/Order Staff. Idempotent.");
    }

    internal sealed record Request(string? Note);
}
