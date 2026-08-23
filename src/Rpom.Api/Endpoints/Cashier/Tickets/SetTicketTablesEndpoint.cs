using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Cashier.SetTicketTables;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Tickets;

internal sealed class SetTicketTablesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/cashier/tickets/{ticketId:long}/tables",
                async (long ticketId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<SetTicketTables.Response> result = await sender.Send(
                        new SetTicketTables.Command(ticketId, request.PrimaryTableId, request.TableIds),
                        ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.TicketTransfer)
            .WithTags("Tickets")
            .WithName("SetTicketTables")
            .Produces<ApiResult<SetTicketTables.Response>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Replace the complete table assignment set of an OPEN restaurant ticket atomically.");
    }

    internal sealed record Request(int PrimaryTableId, IReadOnlyList<int> TableIds);
}
