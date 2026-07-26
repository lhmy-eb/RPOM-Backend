using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.ScrapSchedule;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class ScrapScheduleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("api/schedules/{id:int}",
                async (int id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ScrapSchedule.Command(id), ct);
                    return result.MatchNoContent();
                })
            .RequireAuthorization(Permissions.ScheduleManage)
            .WithTags("Schedules")
            .WithName("ScrapSchedule")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Scrap (soft-delete) a DRAFT schedule, freeing the week for regeneration. Published cannot be scrapped.");
    }
}
