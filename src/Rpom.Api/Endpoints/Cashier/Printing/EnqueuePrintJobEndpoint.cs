using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Cashier.CloseTicket;
using Rpom.Application.Printing.EnqueuePrintJob;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Api.Endpoints.Cashier.Printing;

/// <summary>
///     Generic cashier print trigger. For KET_THUC it closes the ticket first
///     (CloseTicket), then enqueues the final-bill print job. For TAM_TINH it just
///     enqueues. PrinterName is resolved server-side from PrintConfig.
/// </summary>
internal sealed class EnqueuePrintJobEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/print/jobs",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    // KET_THUC: close the ticket before printing the final bill.
                    if (request.PrintType == PrintType.KetThuc &&
                        request.EntityType == PrintEntityType.Ticket)
                    {
                        Result<CloseTicket.Response> close =
                            await sender.Send(new CloseTicket.Command(request.EntityId), ct);
                        if (close.IsFailure)
                        {
                            return close.MatchOk(); // surfaces the failure as problem details
                        }
                    }

                    Result<EnqueuePrintJob.Response> result = await sender.Send(
                        new EnqueuePrintJob.Command(request.PrintType, request.EntityType, request.EntityId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintTrigger)
            .WithTags("Printing")
            .WithName("EnqueuePrintJob")
            .Produces<ApiResult<EnqueuePrintJob.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Enqueue a print job (TAM_TINH or KET_THUC). KET_THUC closes the ticket first.");
    }

    internal sealed record Request(string PrintType, string EntityType, long EntityId);
}
