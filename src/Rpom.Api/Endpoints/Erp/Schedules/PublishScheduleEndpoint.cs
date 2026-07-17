using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.PublishSchedule;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class PublishScheduleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/schedules/{id:int}/publish",
                async (int id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new PublishSchedule.Command(id), ct);
                    return result.MatchNoContent();
                })
            .RequireAuthorization(Permissions.ScheduleManage)
            .WithTags("Schedules")
            .WithName("PublishSchedule")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Publish a DRAFT schedule. Assigned staff can see it immediately; emails sent (P3).");
    }
}
