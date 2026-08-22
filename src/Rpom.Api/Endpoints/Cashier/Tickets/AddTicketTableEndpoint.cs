using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Cashier.AddTicketTable;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Tickets;

internal sealed class AddTicketTableEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cashier/tickets/{ticketId:long}/tables",
                async (long ticketId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<AddTicketTable.Response> result = await sender.Send(
                        new AddTicketTable.Command(ticketId, request.TableId),
                        ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.TicketTransfer)
            .WithTags("Tickets")
            .WithName("AddTicketTable")
            .Produces<ApiResult<AddTicketTable.Response>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Add a same-area secondary table to an OPEN restaurant ticket.");
    }

    internal sealed record Request(int TableId);
}
