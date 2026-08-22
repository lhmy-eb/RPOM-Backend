using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Cashier.ReleaseTicketTable;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Tickets;

internal sealed class ReleaseTicketTableEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("api/cashier/tickets/{ticketId:long}/tables/{tableId:int}",
                async (long ticketId, int tableId, ISender sender, CancellationToken ct) =>
                {
                    Result<ReleaseTicketTable.Response> result = await sender.Send(
                        new ReleaseTicketTable.Command(ticketId, tableId),
                        ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.TicketTransfer)
            .WithTags("Tickets")
            .WithName("ReleaseTicketTable")
            .Produces<ApiResult<ReleaseTicketTable.Response>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Release a secondary table from an OPEN restaurant ticket.");
    }
}
