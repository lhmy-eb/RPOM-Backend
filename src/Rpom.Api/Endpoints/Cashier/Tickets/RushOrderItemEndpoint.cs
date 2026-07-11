using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Cashier.RushOrderItem;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Tickets;

internal sealed class RushOrderItemEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cashier/tickets/{ticketId:long}/order-items/rush",
                async (long ticketId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<RushOrderItem.Response> result =
                        await sender.Send(new RushOrderItem.Command(ticketId, request.OrderItemIds, request.Rush), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.OrderSendKitchen)
            .WithTags("Tickets")
            .WithName("RushOrderItem")
            .Produces<ApiResult<RushOrderItem.Response>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Flag/clear RUSH on one or more order-item lines")
            .WithDescription("Request: route ticketId + JSON body { orderItemIds: long[], rush: bool }. Bumps KITCHEN + FLOOR_PLAN.");
    }

    internal sealed record Request(IReadOnlyList<long> OrderItemIds, bool Rush);
}
