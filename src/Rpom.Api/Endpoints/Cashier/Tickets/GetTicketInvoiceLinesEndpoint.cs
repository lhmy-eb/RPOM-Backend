using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Cashier.GetTicketInvoiceLines;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Tickets;

internal sealed class GetTicketInvoiceLinesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/tickets/{ticketId:long}/invoice-lines",
                async (long ticketId, ISender sender, CancellationToken ct) =>
                {
                    Result<GetTicketInvoiceLines.Response> result =
                        await sender.Send(new GetTicketInvoiceLines.Query(ticketId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.TicketViewDetail)
            .WithTags("Tickets")
            .WithName("GetTicketInvoiceLines")
            .Produces<ApiResult<GetTicketInvoiceLines.Response>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Get the closed ticket's bill item lines from the close-time snapshot.")
            .WithDescription(
                "Request: route ticketId (long). Response: 200 OK — JSON GetTicketInvoiceLines.Response (Lines). " +
                "Reads from TicketInvoice/TicketInvoiceLine directly — independent of whether an EInvoice exists.");
    }
}
