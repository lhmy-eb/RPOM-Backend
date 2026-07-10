using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.GetUnreadKitchenNotificationCount;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class GetUnreadKitchenNotificationCountEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/notifications/unread-count",
                async (ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetUnreadKitchenNotificationCount.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.KdsView)
            .Produces<ApiResult<GetUnreadKitchenNotificationCount.Response>>(StatusCodes.Status200OK)
            .WithTags("Kitchen")
            .WithName("GetUnreadKitchenNotificationCount")
            .WithSummary("KDS: unread kitchen-notification badge for the current staff (Id > read cursor).");
    }
}
