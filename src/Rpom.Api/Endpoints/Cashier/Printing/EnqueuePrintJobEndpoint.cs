using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.EnqueuePrintJob;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Printing;

/// <summary>
///     Generic cashier print trigger — a pure enqueue. PrinterName is resolved
///     server-side from PrintConfig.
///
///     It deliberately does NOT close the ticket. Closing is its own call
///     (POST /api/cashier/tickets/{id}/close), which enqueues the final bill itself
///     when print.auto_print_on_close is on. Keeping close out of here is what lets
///     the same endpoint serve a manual "In kết thúc" and a reprint of an already
///     CLOSED ticket — see 2026-08-07-final-bill-print-flow-design.md §2.3.
/// </summary>
internal sealed class EnqueuePrintJobEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/print/jobs",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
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
            .WithSummary("Enqueue a print job (TAM_TINH, KET_THUC or KIEM_MON). Does not close the ticket.");
    }

    internal sealed record Request(string PrintType, string EntityType, long EntityId);
}
