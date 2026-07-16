using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetPrintData;

namespace Rpom.Api.Endpoints.System.Printing;

internal sealed class GetPrintDataEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/print/data",
                async ([FromQuery] string type, [FromQuery] string entityType,
                       [FromQuery] long entityId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new GetPrintData.Query(type, entityType, entityId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintServiceAccess)
            .WithTags("Printing")
            .WithName("GetPrintData")
            .Produces<ApiResult<GetPrintData.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Bind payload for a print job (shape varies by print type).");
    }
}
