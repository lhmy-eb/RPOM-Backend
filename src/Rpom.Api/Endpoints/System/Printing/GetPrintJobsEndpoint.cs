using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetPrintJobs;

namespace Rpom.Api.Endpoints.System.Printing;

internal sealed class GetPrintJobsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/print/jobs",
                async ([FromQuery] int? counterId, [FromQuery] int? kitchenStationId,
                       [FromQuery] int? take, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new GetPrintJobs.Query(counterId, kitchenStationId, take ?? 20), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintServiceAccess)
            .WithTags("Printing")
            .WithName("GetPrintJobs")
            .Produces<ApiResult<GetPrintJobs.Response>>(StatusCodes.Status200OK)
            .WithSummary("Print Service poll: pending jobs for a counter or kitchen-station scope.");
    }
}
