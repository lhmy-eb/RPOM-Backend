using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Cashier.UpdateTicketGuestCount;

namespace Rpom.Api.Endpoints.Cashier.Tickets;

internal sealed class UpdateTicketGuestCountEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/cashier/tickets/{ticketId:long}/guest-count",
                async (long ticketId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new UpdateTicketGuestCount.Command(ticketId, request.GuestCount), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.TicketOpen)
            .WithTags("Tickets")
            .WithName("UpdateTicketGuestCount")
            .Produces<ApiResult<UpdateTicketGuestCount.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Sửa số khách của phiếu đang mở");
    }

    internal sealed record Request(short GuestCount);
}
