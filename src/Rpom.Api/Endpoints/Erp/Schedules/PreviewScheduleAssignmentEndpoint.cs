using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.PreviewScheduleAssignment;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class PreviewScheduleAssignmentEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/schedules/assignments/{assignmentId:int}/preview",
                async (int assignmentId, [FromQuery] int? staffAccountId, ISender sender, CancellationToken ct) =>
                {
                    Result<PreviewScheduleAssignment.Response> result = await sender.Send(
                        new PreviewScheduleAssignment.Query(assignmentId, staffAccountId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ScheduleManage)
            .WithTags("Schedules")
            .WithName("PreviewScheduleAssignment")
            .Produces<ApiResult<PreviewScheduleAssignment.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Dry-run: warnings (over max weekly hours, min rest, role, …) for assigning "
                + "?staffAccountId= to this slot, WITHOUT saving. Omit staffAccountId to preview a cleared slot.");
    }
}
