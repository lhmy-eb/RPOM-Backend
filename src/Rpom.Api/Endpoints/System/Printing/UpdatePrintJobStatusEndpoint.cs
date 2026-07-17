using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.UpdatePrintJobStatus;

namespace Rpom.Api.Endpoints.System.Printing;

/// <summary>
///     Print Service reports job outcome (PRINTED | FAILED).
///     Called by the Windows Print Service after processing a job.
/// </summary>
internal sealed class UpdatePrintJobStatusEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/print/jobs/{id:long}/status",
                async (long id, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new UpdatePrintJobStatus.Command(id, request.Status, request.ErrorMessage), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintServiceAccess)
            .WithTags("Printing")
            .WithName("UpdatePrintJobStatus")
            .Produces<ApiResult<UpdatePrintJobStatus.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Print Service reports job outcome (PRINTED | FAILED).");
    }

    internal sealed record Request(string Status, string? ErrorMessage);
}
