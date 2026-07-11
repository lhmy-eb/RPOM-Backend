using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.GetKitchenNotifications;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class GetKitchenNotificationsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/notifications",
                async ([FromQuery] long? sinceId, [FromQuery] int? limit,
                    ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new GetKitchenNotifications.Query(sinceId, limit ?? 50), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.KdsView)
            .Produces<ApiResult<GetKitchenNotifications.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithTags("Kitchen")
            .WithName("GetKitchenNotifications")
            .WithSummary("KDS: poll the global kitchen notification feed (ingredient lock/unlock broadcast to all stations). sinceId cursor, newest first.");
    }
}
