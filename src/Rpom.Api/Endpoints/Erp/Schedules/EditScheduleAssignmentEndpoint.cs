using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.EditScheduleAssignment;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class EditScheduleAssignmentEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/schedules/assignments/{assignmentId:int}",
                async (int assignmentId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<EditScheduleAssignment.Response> result = await sender.Send(
                        new EditScheduleAssignment.Command(
                            assignmentId, request.StaffAccountId, request.ExpectedVersion), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ScheduleManage)
            .WithTags("Schedules")
            .WithName("EditScheduleAssignment")
            .Produces<ApiResult<EditScheduleAssignment.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Fill/clear one assignment slot. staffAccountId null clears it. Constraint violations are "
                + "returned as non-blocking warnings; expectedVersion drives optimistic concurrency (409 if stale).");
    }

    internal sealed record Request(int? StaffAccountId, int ExpectedVersion);
}
