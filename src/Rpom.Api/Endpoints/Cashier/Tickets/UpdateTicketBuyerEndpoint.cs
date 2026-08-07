using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Cashier.UpdateTicketBuyer;

namespace Rpom.Api.Endpoints.Cashier.Tickets;

internal sealed class UpdateTicketBuyerEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/cashier/tickets/{ticketId:long}/buyer",
                async (long ticketId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new UpdateTicketBuyer.Command(
                        ticketId, request.CustomerName, request.TaxCode, request.Address,
                        request.Email, request.PhoneNumber, request.Cccd), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.EInvoiceUpdateBuyer)
            .WithTags("Tickets")
            .WithName("UpdateTicketBuyer")
            .Produces<ApiResult<UpdateTicketBuyer.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Cập nhật thông tin người mua HĐĐT trước khi đóng phiếu");
    }

    internal sealed record Request(
        string CustomerName,
        string? TaxCode,
        string? Address,
        string? Email,
        string? PhoneNumber,
        string? Cccd);
}
