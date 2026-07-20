using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.GetSchedule;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class GetScheduleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/schedules/{id:int}",
                async (int id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetSchedule.Query(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ScheduleView)
            .WithTags("Schedules")
            .WithName("GetSchedule")
            .Produces<ApiResult<GetSchedule.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Get a schedule header + its assignment rows (for the shift × Mon–Sun grid).");
    }
}
