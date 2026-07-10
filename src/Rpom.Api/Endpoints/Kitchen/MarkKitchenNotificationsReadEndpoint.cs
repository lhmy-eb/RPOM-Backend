using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.MarkKitchenNotificationsRead;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class MarkKitchenNotificationsReadEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/kitchen/notifications/mark-read",
                async ([FromBody] Request? request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new MarkKitchenNotificationsRead.Command(request?.UpToId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.KdsView)
            .Produces<ApiResult<MarkKitchenNotificationsRead.Response>>(StatusCodes.Status200OK)
            .WithTags("Kitchen")
            .WithName("MarkKitchenNotificationsRead")
            .WithSummary("KDS: advance the current staff's kitchen-notification read cursor. Body { upToId?:long } — omit = mark all read.");
    }

    internal sealed record Request(long? UpToId);
}
